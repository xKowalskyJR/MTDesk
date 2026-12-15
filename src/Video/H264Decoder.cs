using System.Diagnostics;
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
    private GpuFrames? _gpu;
    private GpuDisplay? _display;
    private bool _presented;
    private readonly byte[]?[] _images = new byte[4][];
    private int _slot;
    private long _inputTicks, _outputTicks, _readTicks, _convertTicks, _decoded;

    // Falso depois que a placa de vídeo falha uma vez: daí em diante só o processador decodifica.
    public static bool UseGpu { get; set; } = true;

    // Falso depois que mostrar direto pela placa falha uma vez: daí em diante a imagem passa pela memória.
    public static bool UseDisplay { get; set; } = true;

    // Verdadeiro quando os quadros vão direto da placa para a tela, sem passar pelo processador.
    public bool Displaying => _display is not null;
    public IntPtr Surface => _display?.Surface ?? IntPtr.Zero;

    public bool EnableDisplay()
    {
        if (_gpu is null || !UseDisplay) return false;
        try
        {
            _display = new GpuDisplay(_gpu);
            return true;
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
        {
            UseDisplay = false;
            return false;
        }
    }

    // Decodifica e já deixa o quadro na textura da tela. Verdadeiro se saiu um quadro novo.
    public bool DecodeToDisplay(byte[] stream, int width, int height)
    {
        _presented = false;
        Decode(stream, width, height);
        return _presented;
    }

    public string Kind => _gpu is null ? "processador" : "placa de vídeo";

    public static H264Decoder Create(int width, int height)
    {
        if (UseGpu)
        {
            try { return new H264Decoder(width, height, true); }
            catch (Exception e) when (e is COMException or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
            {
                UseGpu = false;
            }
        }
        return new H264Decoder(width, height, false);
    }

    public H264Decoder(int width, int height) : this(width, height, false) { }

    private H264Decoder(int width, int height, bool gpu)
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
            if (gpu) UseGpuDecoding();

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

    // Entrega ao decodificador o dispositivo Direct3D: ele passa a decodificar na placa de vídeo.
    private void UseGpuDecoding()
    {
        _gpu = GpuFrames.Create();
        Mf.Check(Mf.Method<Mf.MessageCall>(_transform, 23)(_transform, 2, (UIntPtr)(nuint)(nint)_gpu.Manager));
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
        if (_gpu is not null)
        {
            if ((info.Flags & 0x100) == 0) throw new InvalidOperationException("O decodificador não entrega quadros da placa de vídeo.");
            return;
        }
        int size = (int)Math.Max(info.Size, (uint)Yuv.Nv12Size(_codedWidth, _codedHeight));
        if (_outputSample != IntPtr.Zero)
        {
            Mf.Release(ref _outputBuffer);
            Mf.Release(ref _outputSample);
        }
        (_outputSample, _outputBuffer) = Mf.CreateSample(size);
    }

    // Onde o tempo de cada quadro vai desde a última chamada: entrada, decodificação, cópia para a memória e conversão de cor.
    public string Report()
    {
        long frames = Math.Max(1, Interlocked.Exchange(ref _decoded, 0));
        double ms = 1000.0 / Stopwatch.Frequency / frames;
        string text = $"{(_gpu is null ? "proc." : _display is null ? "placa" : "placa direto")} {Interlocked.Exchange(ref _inputTicks, 0) * ms:F1} + {Interlocked.Exchange(ref _outputTicks, 0) * ms:F1} + {Interlocked.Exchange(ref _readTicks, 0) * ms:F1} + {Interlocked.Exchange(ref _convertTicks, 0) * ms:F1} ms";
        return text;
    }

    // Imagens de 11 MB a cada quadro enchiam a memória e o coletor de lixo travava a tela; 4 vetores se revezam.
    private byte[] NextImage(int length)
    {
        _slot = (_slot + 1) % _images.Length;
        if (_images[_slot]?.Length != length) _images[_slot] = new byte[length];
        return _images[_slot]!;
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

        long started = Stopwatch.GetTimestamp();
        int result = Mf.Method<Mf.ProcessInputCall>(_transform, 24)(_transform, 0, _inputSample, 0);
        if (result == Mf.NotAccepting)
        {
            Output(width, height);
            result = Mf.Method<Mf.ProcessInputCall>(_transform, 24)(_transform, 0, _inputSample, 0);
        }
        Mf.Check(result);
        _inputTicks += Stopwatch.GetTimestamp() - started;
        return Output(width, height);
    }

    private byte[]? Output(int width, int height)
    {
        byte[]? image = null;
        while (true)
        {
            if (_gpu is null) Mf.Clear(_outputBuffer);
            var buffer = new Mf.OutputBuffer { Sample = _gpu is null ? _outputSample : IntPtr.Zero };
            long started = Stopwatch.GetTimestamp();
            int result = Mf.Method<Mf.ProcessOutputCall>(_transform, 25)(_transform, 0, 1, ref buffer, out _);
            _outputTicks += Stopwatch.GetTimestamp() - started;
            started = Stopwatch.GetTimestamp();
            if (buffer.Events != IntPtr.Zero) Marshal.Release(buffer.Events);
            if (result == Mf.NeedMoreInput) return image;
            if (result == Mf.StreamChange)
            {
                ChooseOutput();
                continue;
            }
            Mf.Check(result);

            if (_gpu is null)
            {
                Mf.ReadInto(_outputSample, ref _nv12);
                if (_nv12.Length < Yuv.Nv12Size(_codedWidth, _codedHeight)) continue;
            }
            else
            {
                var sample = buffer.Sample;
                if (sample == IntPtr.Zero) continue;
                if (_display is not null)
                {
                    try
                    {
                        var texture = _gpu.Texture(sample, out uint slice);
                        try { _display.Show(texture, slice, width, height); }
                        finally { Mf.Release(ref texture); }
                    }
                    finally { Mf.Release(ref sample); }
                    _readTicks += Stopwatch.GetTimestamp() - started;
                    _decoded++;
                    _presented = true;
                    continue;
                }
                try
                {
                    if (_nv12.Length != Yuv.Nv12Size(_codedWidth, _codedHeight)) _nv12 = new byte[Yuv.Nv12Size(_codedWidth, _codedHeight)];
                    _gpu.Read(sample, _nv12, _codedWidth, _codedHeight);
                }
                finally { Mf.Release(ref sample); }
            }
            _readTicks += Stopwatch.GetTimestamp() - started;
            started = Stopwatch.GetTimestamp();
            image = NextImage(width * height * 4);
            Yuv.ToBgra(_nv12, _codedWidth, _codedHeight, image, width, height);
            _convertTicks += Stopwatch.GetTimestamp() - started;
            _decoded++;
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
        _display?.Dispose();
        _display = null;
        _gpu?.Dispose();
        _gpu = null;
    }
}
