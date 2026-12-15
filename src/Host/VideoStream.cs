using System.Drawing;
using System.Runtime.ExceptionServices;
using MTDesk.Video;

namespace MTDesk.Host;

// A tela em H.264: um fluxo contínuo em vez de pedaços em JPEG.
// Formato de cada quadro: largura e altura visíveis (2 bytes cada), 1 byte (1 = quadro completo) e o fluxo H.264.
// A captura e a conversão do próximo quadro rodam numa thread à parte enquanto o quadro atual é codificado:
// com o jogo pesando na placa de vídeo, as duas etapas juntas passavam de 20 ms.
public sealed class VideoStream : IDisposable
{
    // Com a tela parada o codificador recebe a mesma imagem mais algumas vezes, para a nitidez terminar de chegar.
    private const int Refinements = 8;

    private sealed class Prepared
    {
        public byte[]? Nv12;
        public Size Size;
        public bool Changed;
        public bool Raw;
        public StreamOptions? Options;
        public Exception? Error;
    }

    private H264Encoder? _encoder;
    private int _width, _height, _fps;
    private bool _key = true;
    private int _repeats;

    private readonly byte[][] _buffers = new byte[2][];
    private int _spare = 1;
    private readonly SemaphoreSlim _start = new(0), _done = new(0);
    private Thread? _worker;
    private ScreenCapture? _capture;
    private StreamOptions? _wanted;
    private Prepared? _result;
    private bool _pending, _exit;
    // O próximo quadro só começa a ser capturado perto da hora de usá-lo, senão ele chega pronto e fica esperando, mais velho.
    private double _delay, _prepMin = 6;
    private long _entered;

    public string Kind => _encoder?.Kind ?? "";

    public void Reset()
    {
        Settle();
        _key = true;
        _repeats = 0;
    }

    public byte[]? Next(ScreenCapture capture, StreamOptions options, byte quality, bool forceKey)
    {
        _entered = System.Diagnostics.Stopwatch.GetTimestamp();
        Prepared? prepared = null;
        if (_pending)
        {
            prepared = Receive();
            if (prepared.Options != options) prepared = null;
        }
        prepared ??= Request(capture, options, wait: true);
        if (prepared.Error is not null) ExceptionDispatchInfo.Capture(prepared.Error).Throw();

        if (prepared.Raw)
        {
            _spare = 1 - _spare;
            if (prepared.Changed) _repeats = Refinements;
            else if (_repeats > 0) _repeats--;
            // O quadro seguinte já começa a ser capturado enquanto este é codificado.
            double elapsed = (System.Diagnostics.Stopwatch.GetTimestamp() - _entered) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            _delay = Math.Max(0, 1000.0 / options.Fps - elapsed - _prepMin * 1.3 - 1);
            Request(capture, options, wait: false);
            if (prepared.Nv12 is null) return null;
            Prepare(prepared.Size, quality, options);
            return Pack(_encoder!.EncodeNv12(prepared.Nv12, TakeKey(forceKey, out bool key)), key);
        }

        Bitmap? bitmap = capture.Grab(options, out bool changed);
        if (bitmap is null) return null;
        var size = bitmap.Size;
        if (changed) _repeats = Refinements;
        else if (_repeats > 0) _repeats--;
        else return null;
        Prepare(size, quality, options);
        byte[]? stream = null;
        bool keyed = TakeKey(forceKey, out bool slowKey);
        ScreenCapture.Pixels(bitmap, (scan0, stride) => stream = _encoder!.Encode(scan0, stride, _width, _height, keyed));
        return Pack(stream, slowKey);
    }

    private bool TakeKey(bool forceKey, out bool key)
    {
        key = _key || forceKey;
        _key = false;
        return key;
    }

    private void Prepare(Size size, byte quality, StreamOptions options)
    {
        int fps = Math.Min((int)options.Fps, 120);
        if (_encoder is null || _width != size.Width || _height != size.Height || _fps != fps)
        {
            _encoder?.Dispose();
            _encoder = new H264Encoder(size.Width, size.Height, fps, Bitrate(size.Width, size.Height, fps, quality));
            (_width, _height, _fps) = (size.Width, size.Height, fps);
            _key = true;
        }
        _encoder.SetBitrate(Bitrate(_width, _height, _fps, quality));
    }

    private byte[]? Pack(byte[]? stream, bool key)
    {
        if (stream is null) return null;
        var frame = new byte[5 + stream.Length];
        BitConverter.TryWriteBytes(frame.AsSpan(0), (ushort)_width);
        BitConverter.TryWriteBytes(frame.AsSpan(2), (ushort)_height);
        frame[4] = (byte)(key ? 1 : 0);
        stream.CopyTo(frame, 5);
        return frame;
    }

    // Pede à thread de captura o próximo quadro; com wait, espera por ele.
    private Prepared Request(ScreenCapture capture, StreamOptions options, bool wait)
    {
        if (_worker is null)
        {
            _worker = new Thread(Work) { IsBackground = true, Name = "MTDesk video capture" };
            _worker.Start();
        }
        _capture = capture;
        _wanted = options;
        if (wait) _delay = 0;
        _pending = true;
        _start.Release();
        return wait ? Receive() : null!;
    }

    private Prepared Receive()
    {
        _done.Wait();
        _pending = false;
        return _result!;
    }

    private void Settle()
    {
        if (_pending) Receive();
    }

    private void Work()
    {
        using var pause = new PrecisePause();
        while (true)
        {
            _start.Wait();
            if (_exit) return;
            pause.Wait(_delay, CancellationToken.None);
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            try { _result = Grab(_capture!, _wanted!); }
            catch (Exception e) { _result = new Prepared { Error = e, Options = _wanted }; }
            double took = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            _prepMin = took < _prepMin ? took : _prepMin + (took - _prepMin) * 0.02;
            _done.Release();
        }
    }

    private Prepared Grab(ScreenCapture capture, StreamOptions options)
    {
        var pixels = capture.GrabRaw(options, out bool changed, out var size);
        if (pixels is null) return new Prepared { Options = options };

        var result = new Prepared { Raw = true, Changed = changed, Size = size, Options = options };
        // Parada e sem refinamentos pendentes, o quadro nem precisa ser convertido.
        if (!changed && _repeats == 0) return result;

        int length = Yuv.Nv12Size(Yuv.Align(size.Width), Yuv.Align(size.Height));
        var target = _buffers[_spare];
        if (target is null || target.Length != length) target = _buffers[_spare] = new byte[length];
        Convert(pixels, size, target);
        result.Nv12 = target;
        return result;
    }

    private static unsafe void Convert(byte[] pixels, Size size, byte[] target)
    {
        fixed (byte* start = pixels)
            Yuv.FromBgra((IntPtr)start, size.Width * 4, size.Width, size.Height, target, Yuv.Align(size.Width), Yuv.Align(size.Height));
    }

    // A qualidade escolhida vira taxa de dados: mais pixels e mais quadros pedem mais.
    private static int Bitrate(int width, int height, int fps, byte quality) =>
        (int)Math.Max(1_000_000, (double)width * height * fps * (0.04 + quality / 100.0 * 0.16));

    public void Dispose()
    {
        Settle();
        _exit = true;
        _start.Release();
        _encoder?.Dispose();
        _encoder = null;
    }
}
