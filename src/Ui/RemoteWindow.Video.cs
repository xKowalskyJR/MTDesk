using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MTDesk.Client;
using MTDesk.Video;

namespace MTDesk.Ui;

// Transmissão: automática (H.264 quando o outro PC oferece), "Modo Jogo" (H.264) ou clássica (JPEG).
public partial class RemoteWindow
{
    private const byte TransmissionAuto = 0, TransmissionGame = 1, TransmissionClassic = 2;
    private const int MaxDecodeFailures = 5;

    private readonly object _decoderLock = new();
    private H264Decoder? _decoder;
    private int _decoderWidth, _decoderHeight, _decodeFailures;
    private bool _videoOn;

    private void InitializeVideo()
    {
        foreach (var (value, text) in new[]
        {
            (TransmissionAuto, Loc.T("Auto")),
            (TransmissionGame, Loc.T("Modo Jogo")),
            (TransmissionClassic, Loc.T("Clássica")),
        })
        {
            var button = Pill("transmission", text, value == _saved.Transmission);
            button.ToolTip = value switch
            {
                TransmissionGame => Loc.T("Vídeo H.264 com a placa de vídeo: menos atraso e mais quadros. Bom para jogos."),
                TransmissionClassic => Loc.T("Imagens JPEG só do que mudou. Funciona em qualquer PC."),
                _ => Loc.T("Usa o Modo Jogo quando o outro computador oferece; senão, a clássica."),
            };
            button.Click += (_, _) =>
            {
                _saved.Transmission = value;
                SaveOptions();
                ApplyTransmission();
            };
            TransmissionList.Children.Add(button);
        }
        Closed += (_, _) =>
        {
            lock (_decoderLock)
            {
                _decoder?.Dispose();
                _decoder = null;
            }
        };
    }

    private void ListenVideo(RemoteConnection connection)
    {
        connection.VideoReceived += OnVideo;
        connection.VideoModeReceived += on => Dispatcher.BeginInvoke(() =>
        {
            if (on || !_videoOn) return;
            _videoOn = false;
            ShowBanner(Loc.T("O Modo Jogo falhou no outro computador: usando a transmissão clássica."));
        });
    }

    // Pede ao outro computador o formato que vale agora, se mudou.
    private void ApplyTransmission()
    {
        bool wanted = _saved.Transmission != TransmissionClassic && _features.HasFlag(HostFeatures.Video);
        if (wanted == _videoOn) return;
        _videoOn = wanted;
        _decodeFailures = 0;
        _connection?.Send(Msg.VideoMode, [(byte)(wanted ? 1 : 0)]);
    }

    private sealed record Decoded(byte[] Image, int Width, int Height);

    private Decoded? _latest;
    private System.Windows.Interop.D3DImage? _gpuImage;
    private int _presentQueued;

    // O quadro já está na textura que o WPF desenha: só avisa que ela mudou.
    private void PresentGpu()
    {
        Volatile.Write(ref _presentQueued, 0);
        lock (_decoderLock)
        {
            if (_ended || _decoder is not { Displaying: true } decoder) return;
            _gpuImage ??= new System.Windows.Interop.D3DImage(96, 96);
            if (!ReferenceEquals(Screen.Source, _gpuImage))
            {
                _canvas = null;
                Screen.Source = _gpuImage;
                Waiting.Visibility = Visibility.Collapsed;
            }
            _gpuImage.Lock();
            _gpuImage.SetBackBuffer(System.Windows.Interop.D3DResourceType.IDirect3DSurface9, decoder.Surface);
            _gpuImage.AddDirtyRect(new Int32Rect(0, 0, _decoderWidth, _decoderHeight));
            _gpuImage.Unlock();
        }
    }

    // O que aparece na tela remota agora, como imagem comum.
    private BitmapSource? CurrentFrame()
    {
        if (_canvas is not null) return _canvas;
        if (_gpuImage is null || !ReferenceEquals(Screen.Source, _gpuImage) || _decoderWidth == 0) return null;
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen()) context.DrawImage(_gpuImage, new System.Windows.Rect(0, 0, _decoderWidth, _decoderHeight));
        var bitmap = new RenderTargetBitmap(_decoderWidth, _decoderHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private (int Width, int Height)? RemoteSize =>
        _canvas is not null ? (_canvas.PixelWidth, _canvas.PixelHeight)
        : ReferenceEquals(Screen.Source, _gpuImage) && _decoderWidth > 0 ? (_decoderWidth, _decoderHeight) : null;

    private void OnVideo(byte[] data)
    {
        int width = BitConverter.ToUInt16(data, 0), height = BitConverter.ToUInt16(data, 2);
        byte[]? image = null;
        bool shown = false, direct;
        long started = Stopwatch.GetTimestamp();
        try
        {
            lock (_decoderLock)
            {
                if (_ended) return;
                if (_decoder is null || _decoderWidth != width || _decoderHeight != height)
                {
                    _decoder?.Dispose();
                    _decoder = H264Decoder.Create(width, height);
                    _decoder.EnableDisplay();
                    Log.Write($"decodificador H.264: {_decoder.Kind}{(_decoder.Displaying ? ", direto na tela" : "")}");
                    (_decoderWidth, _decoderHeight) = (width, height);
                }
                direct = _decoder.Displaying;
                if (direct) shown = _decoder.DecodeToDisplay(data[5..], width, height);
                else image = _decoder.Decode(data[5..], width, height);
            }
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException or DllNotFoundException)
        {
            lock (_decoderLock)
            {
                // Se a placa de vídeo falhou, o próximo decodificador usa o processador.
                if (_decoder?.Displaying == true) H264Decoder.UseDisplay = false;
                else if (_decoder?.Kind == "placa de vídeo") H264Decoder.UseGpu = false;
                _decoder?.Dispose();
                _decoder = null;
            }
            _connection?.Send(Msg.FrameAck);
            if (++_decodeFailures >= MaxDecodeFailures)
            {
                _decodeFailures = 0;
                Log.Write($"vídeo H.264 não decodificou: {e.Message}");
                Dispatcher.BeginInvoke(() =>
                {
                    _saved.Transmission = TransmissionClassic;
                    ApplyTransmission();
                    ShowBanner(Loc.T("O Modo Jogo não funcionou neste computador: usando a transmissão clássica."));
                });
            }
            else _connection?.Send(Msg.KeyRequest);
            return;
        }

        CountFrame(data.Length, Stopwatch.GetTimestamp() - started);
        if (direct)
        {
            _connection?.Send(Msg.FrameAck);
            if (!shown) return;
            _decodeFailures = 0;
            if (Interlocked.Exchange(ref _presentQueued, 1) == 0) Dispatcher.BeginInvoke(DispatcherPriority.Render, PresentGpu);
            return;
        }
        if (image is null)
        {
            _connection?.Send(Msg.FrameAck);
            return;
        }
        _decodeFailures = 0;
        // Confirma já: o outro PC manda o próximo quadro enquanto este é desenhado. Se a tela atrasar, só o mais novo é desenhado.
        _connection?.Send(Msg.FrameAck);
        if (Interlocked.Exchange(ref _latest, new Decoded(image, width, height)) is not null) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            if (Interlocked.Exchange(ref _latest, null) is not { } frame) return;
            var (image, width, height) = (frame.Image, frame.Width, frame.Height);
            if (_canvas is null || _canvas.PixelWidth != width || _canvas.PixelHeight != height)
            {
                _canvas = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
                Screen.Source = _canvas;
                Waiting.Visibility = Visibility.Collapsed;
            }
            _canvas.WritePixels(new Int32Rect(0, 0, width, height), image, width * 4, 0);
        });
    }
}
