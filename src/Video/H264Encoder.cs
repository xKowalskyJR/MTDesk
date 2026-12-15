using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MTDesk.Video;

// Codifica a tela em H.264 com o codificador do Windows: o da placa de vídeo quando existe, senão o do processador.
public sealed class H264Encoder : IDisposable
{
    private const int BeginStreaming = 0x10000000, StartOfStream = 0x10000003;
    private const uint NeedInputEvent = 601, HaveOutputEvent = 602;

    private static bool? _supported;

    private readonly IntPtr _transform;
    private readonly IntPtr _codec;
    private readonly IntPtr _events;
    private readonly bool _async;
    private readonly bool _providesSamples;
    private readonly int _fps;
    private IntPtr _outputSample, _outputBuffer;
    private IntPtr _inputSample, _inputBuffer;
    private readonly byte[] _nv12;
    private long _time;
    private int _needInput;
    private int _bitrate;
    private readonly Queue<byte[]> _ready = new();

    public int CodedWidth { get; }
    public int CodedHeight { get; }

    // Qual codificador está em uso, para o log.
    public string Kind { get; }

    // Vale a pena oferecer o H.264? Só se um codificador abrir de verdade neste PC.
    public static bool Supported
    {
        get
        {
            if (_supported is { } known) return known;
            try
            {
                using var probe = new H264Encoder(1280, 720, 30, 4_000_000);
                _supported = true;
            }
            catch (Exception e) when (e is COMException or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException or InvalidCastException)
            {
                _supported = false;
            }
            return _supported.Value;
        }
    }

    public H264Encoder(int width, int height, int fps, int bitrate)
    {
        Mf.Start();
        CodedWidth = Yuv.Align(width);
        CodedHeight = Yuv.Align(height);
        _fps = Math.Max(1, fps);
        _bitrate = bitrate;
        _nv12 = new byte[Yuv.Nv12Size(CodedWidth, CodedHeight)];

        // Primeiro o da placa de vídeo; se não abrir, o do próprio Windows.
        Exception? last = null;
        foreach (var (flags, kind) in new[] { (0x4u | 0x40u, "placa de vídeo"), (0x1u | 0x10u | 0x40u, "processador") })
        {
            List<IntPtr> activators;
            try { activators = Mf.Encoders(flags); }
            catch (COMException e) { last = e; continue; }
            foreach (var activator in activators)
            {
                IntPtr transform = IntPtr.Zero;
                try
                {
                    var id = Mf.TransformId;
                    Mf.Check(Mf.Method<Mf.ActivateCall>(activator, 33)(activator, ref id, out transform));
                    Configure(transform, out _async, out _providesSamples, out _codec, out _events);
                    _transform = transform;
                    Kind = kind;
                    foreach (var other in activators) { var o = other; Mf.Release(ref o); }
                    return;
                }
                catch (Exception e) when (e is COMException or InvalidOperationException)
                {
                    last = e;
                    Mf.Release(ref transform);
                }
            }
            foreach (var other in activators) { var o = other; Mf.Release(ref o); }
        }
        throw new InvalidOperationException("Nenhum codificador H.264 disponível.", last);
    }

    private void Configure(IntPtr transform, out bool async, out bool provides, out IntPtr codec, out IntPtr events)
    {
        async = false;
        codec = events = IntPtr.Zero;
        var attributes = IntPtr.Zero;
        Mf.Check(Mf.Method<Mf.GetAttributesCall>(transform, 8)(transform, out attributes));
        try
        {
            if (Mf.TryGetUInt(attributes, Mf.AsyncFlag, out uint flag) && flag != 0)
            {
                async = true;
                Mf.Set(attributes, Mf.AsyncUnlock, 1u);
            }
            Mf.Set(attributes, Mf.LowLatency, 1u);
        }
        catch (COMException) { }
        finally { Mf.Release(ref attributes); }

        var output = Mf.CreateType(Mf.H264, CodedWidth, CodedHeight, _fps, (uint)_bitrate, 77);
        try { Mf.Check(Mf.Method<Mf.SetTypeCall>(transform, 16)(transform, 0, output, 0)); }
        finally { Mf.Release(ref output); }
        var input = Mf.CreateType(Mf.Nv12, CodedWidth, CodedHeight, _fps);
        try { Mf.Check(Mf.Method<Mf.SetTypeCall>(transform, 15)(transform, 0, input, 0)); }
        finally { Mf.Release(ref input); }

        var codecId = Mf.CodecApiId;
        Marshal.QueryInterface(transform, ref codecId, out codec);
        Mf.Codec(codec, Mf.ApiLowLatency, true);
        Mf.Codec(codec, Mf.ApiRateControl, 0u); // taxa constante
        Mf.Codec(codec, Mf.ApiBitrate, (uint)_bitrate);
        Mf.Codec(codec, Mf.ApiGop, 0xFFFFFFFFu);
        Mf.Codec(codec, Mf.ApiBFrames, 0u);

        var eventsId = Mf.EventGeneratorId;
        if (async) Mf.Check(Marshal.QueryInterface(transform, ref eventsId, out events));

        Mf.Check(Mf.Method<Mf.GetOutputInfoCall>(transform, 7)(transform, 0, out var info));
        provides = (info.Flags & 0x100) != 0;
        if (!provides) (_outputSample, _outputBuffer) = Mf.CreateSample((int)Math.Max(info.Size, 1 << 20));

        Mf.Check(Mf.Method<Mf.MessageCall>(transform, 23)(transform, BeginStreaming, UIntPtr.Zero));
        Mf.Check(Mf.Method<Mf.MessageCall>(transform, 23)(transform, StartOfStream, UIntPtr.Zero));
        (_inputSample, _inputBuffer) = Mf.CreateSample(_nv12.Length);
    }

    public void SetBitrate(int bitrate)
    {
        if (Math.Abs(bitrate - _bitrate) < _bitrate / 8) return;
        _bitrate = bitrate;
        Mf.Codec(_codec, Mf.ApiBitrate, (uint)bitrate);
    }

    // Devolve o fluxo H.264 do quadro (null se o codificador ainda não terminou).
    public byte[]? Encode(IntPtr bgra, int stride, int width, int height, bool keyFrame)
    {
        Yuv.FromBgra(bgra, stride, width, height, _nv12, CodedWidth, CodedHeight);
        return EncodeNv12(_nv12, keyFrame);
    }

    // Recebe o quadro já convertido (Yuv.FromBgra), para a conversão poder acontecer enquanto o quadro anterior é codificado.
    public byte[]? EncodeNv12(byte[] nv12, bool keyFrame)
    {
        if (nv12.Length != _nv12.Length) throw new ArgumentException("Tamanho do quadro.");
        if (keyFrame) Mf.Codec(_codec, Mf.ApiForceKey, 1u);

        Mf.Clear(_inputBuffer);
        Mf.Write(_inputBuffer, nv12);
        Mf.Stamp(_inputSample, _time, 10_000_000L / _fps);
        _time += 10_000_000L / _fps;

        if (_async) return EncodeAsync();
        int result = Mf.Method<Mf.ProcessInputCall>(_transform, 24)(_transform, 0, _inputSample, 0);
        if (result == Mf.NotAccepting)
        {
            Drain();
            result = Mf.Method<Mf.ProcessInputCall>(_transform, 24)(_transform, 0, _inputSample, 0);
        }
        Mf.Check(result);
        Drain();
        return Take();
    }

    private byte[]? EncodeAsync()
    {
        var clock = Stopwatch.StartNew();
        while (_needInput == 0 && clock.ElapsedMilliseconds < 250) Pump(clock);
        if (_needInput == 0) return Take();
        Mf.Check(Mf.Method<Mf.ProcessInputCall>(_transform, 24)(_transform, 0, _inputSample, 0));
        _needInput--;
        while (_ready.Count == 0 && clock.ElapsedMilliseconds < 250) Pump(clock);
        return Take();
    }

    // Trata os avisos do codificador assíncrono: pede mais imagem ou entrega o que ficou pronto.
    // Nos primeiros milissegundos fica checando sem dormir: um Sleep(1) custa 1 a 2 ms em cada quadro.
    private void Pump(Stopwatch clock)
    {
        int result = Mf.Method<Mf.GetEventCall>(_events, 3)(_events, 1, out var mediaEvent);
        if (result == Mf.NoEvents)
        {
            if (clock.ElapsedMilliseconds < 8) Thread.SpinWait(200); else Thread.Sleep(1);
            return;
        }
        Mf.Check(result);
        try
        {
            Mf.Check(Mf.Method<Mf.EventTypeCall>(mediaEvent, 33)(mediaEvent, out uint type));
            if (type == NeedInputEvent) _needInput++;
            else if (type == HaveOutputEvent) Drain();
        }
        finally { Mf.Release(ref mediaEvent); }
    }

    private void Drain()
    {
        while (true)
        {
            var buffer = new Mf.OutputBuffer { Sample = _providesSamples ? IntPtr.Zero : _outputSample };
            if (!_providesSamples) Mf.Clear(_outputBuffer);
            int result = Mf.Method<Mf.ProcessOutputCall>(_transform, 25)(_transform, 0, 1, ref buffer, out _);
            if (buffer.Events != IntPtr.Zero) Marshal.Release(buffer.Events);
            if (result == Mf.NeedMoreInput) return;
            if (result == Mf.StreamChange) continue;
            Mf.Check(result);
            if (buffer.Sample == IntPtr.Zero) return;
            try { _ready.Enqueue(Mf.Read(buffer.Sample)); }
            finally
            {
                if (_providesSamples) { var sample = buffer.Sample; Mf.Release(ref sample); }
            }
            if (_async) return;
        }
    }

    private byte[]? Take()
    {
        if (_ready.Count == 0) return null;
        if (_ready.Count == 1) return _ready.Dequeue();
        using var all = new MemoryStream();
        while (_ready.Count > 0) all.Write(_ready.Dequeue());
        return all.ToArray();
    }

    public void Dispose()
    {
        if (_transform != IntPtr.Zero)
        {
            try { Mf.Method<Mf.MessageCall>(_transform, 23)(_transform, 0x10000001, UIntPtr.Zero); } catch (COMException) { }
        }
        var transform = _transform;
        var codec = _codec;
        var events = _events;
        var inputSample = _inputSample;
        var inputBuffer = _inputBuffer;
        var outputSample = _outputSample;
        var outputBuffer = _outputBuffer;
        Mf.Release(ref inputBuffer);
        Mf.Release(ref inputSample);
        Mf.Release(ref outputBuffer);
        Mf.Release(ref outputSample);
        Mf.Release(ref events);
        Mf.Release(ref codec);
        Mf.Release(ref transform);
    }
}
