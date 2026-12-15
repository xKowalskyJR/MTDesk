using System.Runtime.InteropServices;

namespace MTDesk.Video;

// Decodifica o H.264 que vem do outro computador, com o decodificador do Windows.
public sealed class H264Decoder : IDisposable
{
    private const int BeginStreaming = 0x10000000, StartOfStream = 0x10000003;

    private readonly IntPtr _transform;
    private readonly int _codedWidth, _codedHeight;
    private IntPtr _inputSample, _inputBuffer, _outputSample, _outputBuffer;
    private byte[] _nv12 = [];
    private long _time;

    public H264Decoder(int width, int height)
    {
        Mf.Start();
        _codedWidth = Yuv.Align(width);
        _codedHeight = Yuv.Align(height);
        _transform = Mf.Create(Mf.DecoderClass);
        try
        {
            var attributes = IntPtr.Zero;
            if (Mf.Method<Mf.GetAttributesCall>(_transform, 8)(_transform, out attributes) >= 0)
            {
                try { Mf.Set(attributes, Mf.LowLatency, 1u); }
                catch (COMException) { }
                finally { Mf.Release(ref attributes); }
            }

            var input = Mf.CreateType(Mf.H264, _codedWidth, _codedHeight, 60);
            try { Mf.Check(Mf.Method<Mf.SetTypeCall>(_transform, 15)(_transform, 0, input, 0)); }
            finally { Mf.Release(ref input); }
            ChooseOutput();

            (_inputSample, _inputBuffer) = Mf.CreateSample(1 << 22);
            Mf.Check(Mf.Method<Mf.MessageCall>(_transform, 23)(_transform, BeginStreaming, UIntPtr.Zero));
            Mf.Check(Mf.Method<Mf.MessageCall>(_transform, 23)(_transform, StartOfStream, UIntPtr.Zero));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    // Escolhe a saída em NV12 entre as que o decodificador oferece.
    private void ChooseOutput()
    {
        for (uint index = 0; ; index++)
        {
            int result = Mf.Method<Mf.GetTypeCall>(_transform, 14)(_transform, 0, index, out var type);
            if (result < 0) throw new InvalidOperationException("O decodificador não oferece NV12.");
            try
            {
                var subtype = Mf.Nv12;
                var id = Mf.Subtype;
                Mf.Check(Mf.Method<GetGuidCall>(type, 10)(type, ref id, out var found));
                if (found != subtype) continue;
                Mf.Check(Mf.Method<Mf.SetTypeCall>(_transform, 16)(_transform, 0, type, 0));
                break;
            }
            finally { Mf.Release(ref type); }
        }

        Mf.Check(Mf.Method<Mf.GetOutputInfoCall>(_transform, 7)(_transform, 0, out var info));
        int size = (int)Math.Max(info.Size, (uint)Yuv.Nv12Size(_codedWidth, _codedHeight));
        if (_outputSample != IntPtr.Zero)
        {
            Mf.Release(ref _outputBuffer);
            Mf.Release(ref _outputSample);
        }
        (_outputSample, _outputBuffer) = Mf.CreateSample(size);
    }

    private delegate int GetGuidCall(IntPtr self, ref Guid key, out Guid value);

    // Devolve a imagem pronta (BGRA, tamanho visível) ou null se o decodificador ainda guarda o quadro.
    public byte[]? Decode(byte[] stream, int width, int height)
    {
        if (stream.Length > 1 << 22) throw new InvalidOperationException("Quadro grande demais.");
        Mf.Clear(_inputBuffer);
        Mf.Write(_inputBuffer, stream);
        Mf.Stamp(_inputSample, _time, 166_666);
        _time += 166_666;

        int result = Mf.Method<Mf.ProcessInputCall>(_transform, 24)(_transform, 0, _inputSample, 0);
        if (result == Mf.NotAccepting)
        {
            Output(width, height);
            result = Mf.Method<Mf.ProcessInputCall>(_transform, 24)(_transform, 0, _inputSample, 0);
        }
        Mf.Check(result);
        return Output(width, height);
    }

    private byte[]? Output(int width, int height)
    {
        byte[]? image = null;
        while (true)
        {
            Mf.Clear(_outputBuffer);
            var buffer = new Mf.OutputBuffer { Sample = _outputSample };
            int result = Mf.Method<Mf.ProcessOutputCall>(_transform, 25)(_transform, 0, 1, ref buffer, out _);
            if (buffer.Events != IntPtr.Zero) Marshal.Release(buffer.Events);
            if (result == Mf.NeedMoreInput) return image;
            if (result == Mf.StreamChange)
            {
                ChooseOutput();
                continue;
            }
            Mf.Check(result);

            _nv12 = Mf.Read(_outputSample);
            if (_nv12.Length < Yuv.Nv12Size(_codedWidth, _codedHeight)) continue;
            image = new byte[width * height * 4];
            Yuv.ToBgra(_nv12, _codedWidth, _codedHeight, image, width, height);
        }
    }

    public void Dispose()
    {
        var transform = _transform;
        var inputBuffer = _inputBuffer;
        var inputSample = _inputSample;
        var outputBuffer = _outputBuffer;
        var outputSample = _outputSample;
        Mf.Release(ref inputBuffer);
        Mf.Release(ref inputSample);
        Mf.Release(ref outputBuffer);
        Mf.Release(ref outputSample);
        Mf.Release(ref transform);
    }
}
