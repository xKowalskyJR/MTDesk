using System.Runtime.InteropServices;
using MTDesk.Video;

namespace MTDesk.Host;

// A tela em H.264: um fluxo contínuo em vez de pedaços em JPEG.
// Formato de cada quadro: largura e altura visíveis (2 bytes cada), 1 byte (1 = quadro completo) e o fluxo H.264.
public sealed class VideoStream : IDisposable
{
    // Com a tela parada o codificador recebe a mesma imagem mais algumas vezes, para a nitidez terminar de chegar.
    private const int Refinements = 8;

    private H264Encoder? _encoder;
    private int _width, _height, _fps;
    private bool _key = true;
    private int _repeats;

    public string Kind => _encoder?.Kind ?? "";

    public void Reset()
    {
        _key = true;
        _repeats = 0;
    }

    public byte[]? Next(ScreenCapture capture, StreamOptions options, byte quality, bool forceKey)
    {
        var pixels = capture.GrabRaw(options, out bool changed, out var size);
        System.Drawing.Bitmap? bitmap = null;
        if (pixels is null)
        {
            bitmap = capture.Grab(options, out changed);
            if (bitmap is null) return null;
            size = bitmap.Size;
        }
        if (changed) _repeats = Refinements;
        else if (_repeats > 0) _repeats--;
        else return null;

        int fps = Math.Min((int)options.Fps, 60);
        if (_encoder is null || _width != size.Width || _height != size.Height || _fps != fps)
        {
            _encoder?.Dispose();
            _encoder = new H264Encoder(size.Width, size.Height, fps, Bitrate(size.Width, size.Height, fps, quality));
            (_width, _height, _fps) = (size.Width, size.Height, fps);
            _key = true;
        }
        _encoder.SetBitrate(Bitrate(_width, _height, _fps, quality));

        bool key = _key || forceKey;
        _key = false;
        byte[]? stream = null;
        if (pixels is not null) stream = EncodeRaw(pixels, key);
        else ScreenCapture.Pixels(bitmap!, (scan0, stride) => stream = _encoder.Encode(scan0, stride, _width, _height, key));
        if (stream is null) return null;

        var frame = new byte[5 + stream.Length];
        BitConverter.TryWriteBytes(frame.AsSpan(0), (ushort)_width);
        BitConverter.TryWriteBytes(frame.AsSpan(2), (ushort)_height);
        frame[4] = (byte)(key ? 1 : 0);
        stream.CopyTo(frame, 5);
        return frame;
    }

    private unsafe byte[]? EncodeRaw(byte[] pixels, bool key)
    {
        fixed (byte* start = pixels) return _encoder!.Encode((IntPtr)start, _width * 4, _width, _height, key);
    }

    // A qualidade escolhida vira taxa de dados: mais pixels e mais quadros pedem mais.
    private static int Bitrate(int width, int height, int fps, byte quality) =>
        (int)Math.Max(1_000_000, (double)width * height * fps * (0.04 + quality / 100.0 * 0.16));

    public void Dispose()
    {
        _encoder?.Dispose();
        _encoder = null;
    }
}
