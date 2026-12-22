using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Windows.Forms;

namespace MTDesk.Host;

public sealed class HostServer : IDisposable
{
    private const int HandshakeTimeoutMs = 10_000;
    private const int SessionTimeoutMs = 15_000;

    private readonly TcpListener _listener;
    private readonly Func<IPAddress, IPAddress, bool> _isAllowed;
    private readonly X509Certificate2 _certificate = CreateCertificate();
    private readonly byte[] _certificateHash;
    private readonly byte[] _salt = RandomNumberGenerator.GetBytes(Protocol.SaltSize);
    private readonly byte[] _key;
    private readonly Lockout _lockout = new();
    private readonly SemaphoreSlim _handshakes = new(8);
    private readonly object _sync = new();
    private readonly HashSet<TcpClient> _clients = new();
    private TcpClient? _session;
    private UdpHost? _udp;
    private readonly int _port;
    private volatile bool _stopped;

    // Vale a partir da próxima conexão. Quem está controlando também pode mudar.
    public volatile bool Privacy;

    // Onde salvar os arquivos recebidos; sem valor, a área de trabalho.
    public string? FilesFolder { get; set; }

    public event Action<IPAddress>? SessionStarted;
    public event Action? SessionEnded;
    public event Action<string>? Log;

    public bool HasSession
    {
        get { lock (_sync) return _session is not null; }
    }

    public HostServer(int port, string password, Func<IPAddress, IPAddress, bool> isAllowed)
    {
        _isAllowed = isAllowed;
        _port = port;
        _certificateHash = _certificate.GetCertHash(HashAlgorithmName.SHA256);
        _key = Protocol.DeriveKey(password, _salt);
        _listener = new TcpListener(IPAddress.Any, port);
    }

    public void Start()
    {
        _listener.Start();
        try { _udp = new UdpHost(_port); }
        catch (SocketException e) { Log?.Invoke($"UDP indisponível: {e.Message}"); }
        new Thread(AcceptLoop) { IsBackground = true, Name = "accept" }.Start();
    }

    public void DisconnectSession()
    {
        lock (_sync) _session?.Close();
    }

    public void Dispose()
    {
        _stopped = true;
        _listener.Stop();
        _udp?.Dispose();
        lock (_sync)
            foreach (var client in _clients) client.Close();
        _certificate.Dispose();
    }

    private static X509Certificate2 CreateCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=MTDesk", key, HashAlgorithmName.SHA256);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));
        // O SChannel do Windows não aceita chave efêmera, por isso a ida e volta em PFX.
        return new X509Certificate2(certificate.Export(X509ContentType.Pfx));
    }

    private void AcceptLoop()
    {
        while (!_stopped)
        {
            TcpClient client;
            IPAddress local, remote;
            try
            {
                client = _listener.AcceptTcpClient();
                local = ((IPEndPoint)client.Client.LocalEndPoint!).Address;
                remote = ((IPEndPoint)client.Client.RemoteEndPoint!).Address;
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException or InvalidOperationException)
            {
                if (_stopped) return;
                continue;
            }

            if (!_isAllowed(local, remote))
            {
                Log?.Invoke(Loc.F("Conexão recusada de {0} (fora da rede escolhida).", remote));
                client.Close();
                continue;
            }
            if (!_handshakes.Wait(0))
            {
                client.Close();
                continue;
            }
            new Thread(() => Handle(client, remote)) { IsBackground = true, Name = "session" }.Start();
        }
    }

    private void Handle(TcpClient client, IPAddress address)
    {
        bool handshaking = true;
        bool isSession = false;
        lock (_sync) _clients.Add(client);
        try
        {
            if (_stopped) return;
            client.NoDelay = true;
            client.ReceiveTimeout = client.SendTimeout = HandshakeTimeoutMs;
            using var stream = new SslStream(client.GetStream());

            // Prazo total: os timeouts do socket não param quem manda um byte por vez.
            using (new System.Threading.Timer(_ => client.Close(), null, HandshakeTimeoutMs, Timeout.Infinite))
            {
                stream.AuthenticateAsServer(new SslServerAuthenticationOptions
                {
                    ServerCertificate = _certificate,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                });

                var proof = Authenticate(stream, address);
                if (proof is null) return;

                lock (_sync)
                {
                    if (_session is null) { _session = client; isSession = true; }
                }
                Protocol.Write(stream, Msg.AuthResult,
                    isSession ? [(byte)AuthStatus.Ok, .. proof] : [(byte)AuthStatus.Busy]);
                if (!isSession) return;
            }
            _handshakes.Release();
            handshaking = false;

            client.ReceiveTimeout = client.SendTimeout = SessionTimeoutMs;
            Log?.Invoke(Loc.F("{0} conectou.", address));
            SessionStarted?.Invoke(address);
            RunSession(client, stream);
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException
            or InvalidDataException or InvalidOperationException or AuthenticationException)
        {
        }
        finally
        {
            client.Close();
            if (handshaking) _handshakes.Release();
            lock (_sync)
            {
                _clients.Remove(client);
                if (isSession) _session = null;
            }
            if (isSession)
            {
                Log?.Invoke(Loc.F("{0} desconectou.", address));
                SessionEnded?.Invoke();
            }
        }
    }

    // Devolve a prova do servidor se a senha estiver certa; senão responde o motivo e devolve null.
    private byte[]? Authenticate(Stream stream, IPAddress address)
    {
        if (_lockout.IsLocked(address))
        {
            Protocol.Write(stream, Msg.AuthResult, [(byte)AuthStatus.Locked]);
            return null;
        }

        var serverNonce = RandomNumberGenerator.GetBytes(Protocol.NonceSize);
        Protocol.Write(stream, Msg.Hello, [.. Protocol.Magic, .. _salt, .. serverNonce]);

        var (type, payload) = Protocol.Read(stream, Protocol.MaxHandshakeMessage);
        if (type != Msg.Auth || payload.Length != Protocol.NonceSize + Protocol.MacSize) return null;
        var clientNonce = payload[..Protocol.NonceSize];
        var proof = payload[Protocol.NonceSize..];

        var status = _lockout.Check(address, () => CryptographicOperations.FixedTimeEquals(
            proof, Protocol.Proof(_key, "client", _certificateHash, serverNonce, clientNonce)));

        if (status != AuthStatus.Ok)
        {
            Log?.Invoke(Loc.F(status == AuthStatus.Locked ? "{0} está bloqueado." : "Senha incorreta recebida de {0}.", address));
            Protocol.Write(stream, Msg.AuthResult, [(byte)status]);
            return null;
        }

        return Protocol.Proof(_key, "server", _certificateHash, clientNonce, serverNonce);
    }

    private void RunSession(TcpClient client, Stream stream)
    {
        var writeLock = new object();
        var input = new InputInjector();
        using var credits = new SemaphoreSlim(LinkPacer.FramesInFlight);
        var pacer = new LinkPacer();
        // Sem using: a thread do som pode terminar depois da sessão.
        var stop = new CancellationTokenSource();

        void Send(Msg type, ReadOnlySpan<byte> payload)
        {
            lock (writeLock) Protocol.Write(stream, type, payload);
        }

        var options = StreamOptions.Default;
        Send(Msg.Screens, Encoding.UTF8.GetBytes(ScreenCapture.List()));

        var features = HostFeatures.Extras | HostFeatures.SendsFiles;
        if (AdminMode.Active)
            features |= HostFeatures.PrivacyAllowed | (PrivacyScreen.Installed ? HostFeatures.PrivacyInstalled : 0);
        if (Video.H264Encoder.Supported) features |= HostFeatures.Video;
        Send(Msg.Features, [(byte)features]);

        void TrySend(Msg type, byte[] payload)
        {
            try { Send(type, payload); }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
        }

        // O papel de parede vai para o cartão deste computador na lista de quem controla.
        Task.Run(() =>
        {
            if (Wallpaper.Load() is { } picture) TrySend(Msg.Wallpaper, picture);
        });

        var cover = new SessionPrivacy(state => TrySend(Msg.Privacy, [(byte)state]), text => Log?.Invoke(text),
            typed => CryptographicOperations.FixedTimeEquals(Protocol.DeriveKey(typed, _salt), _key));
        if (Privacy) cover.Show();
        else Send(Msg.Privacy, [(byte)PrivacyState.Off]);

        using var files = new FileReceiver(FilesFolder);
        // Arquivos arrastados daqui para fora da tela de quem controla.
        var channel = new HostFileChannel(TrySend, stop.Token);
        var outgoing = new FileSender(channel);
        List<SendItem>? offered = null;
        CancellationTokenSource? sending = null;
        ClipboardSync? clipboard = null;
        var copied = Task.CompletedTask;
        // Se a captura travar (driver de vídeo, troca para a área segura do Windows), a thread é abandonada e uma nova assume.
        Thread? video = null;
        CancellationTokenSource? videoStop = null;
        int videoMode = 0, keyRequested = 0;
        void VideoFailed(string reason)
        {
            Volatile.Write(ref videoMode, 0);
            Log?.Invoke(Loc.F("O vídeo H.264 falhou ({0}). Voltando para JPEG.", reason));
            TrySend(Msg.VideoMode, [0]);
        }
        // O vídeo H.264 vai por UDP quando o outro lado confirma que recebe; senão segue pelo TCP.
        UdpSession? datagrams = null;
        if (_udp is not null && Video.H264Encoder.Supported && client.Client.RemoteEndPoint is IPEndPoint peer)
        {
            datagrams = _udp.Open(peer.Address, input,
                () => { pacer.Acked(); if (credits.CurrentCount < LinkPacer.FramesInFlight) credits.Release(); },
                () => Volatile.Write(ref keyRequested, 1));
            byte[] offer = new byte[2 + UdpWire.KeySize];
            BinaryPrimitives.WriteUInt16LittleEndian(offer, (ushort)_udp.Port);
            datagrams.Key.CopyTo(offer, 2);
            Send(Msg.UdpOffer, offer);
        }
        var pulse = new VideoPulse();
        void StartVideo()
        {
            videoStop?.Cancel();
            var token = (videoStop = CancellationTokenSource.CreateLinkedTokenSource(stop.Token)).Token;
            var mine = pulse = new VideoPulse();
            video = new Thread(() => VideoLoop(client, Send, credits, pacer, () => Volatile.Read(ref options), token, mine,
                () => Volatile.Read(ref videoMode) == 1, () => Interlocked.Exchange(ref keyRequested, 0) == 1, VideoFailed, datagrams))
            { IsBackground = true, Name = "video" };
            video.Start();
        }
        var watchdog = new Thread(() =>
        {
            while (!stop.Token.WaitHandle.WaitOne(1000))
            {
                var current = pulse;
                if (!current.Capturing || Environment.TickCount64 - current.Since < CaptureLimitMs) continue;
                Log?.Invoke(Loc.T("A captura de tela travou. Reiniciando a captura."));
                TrySend(Msg.Status, Encoding.UTF8.GetBytes(Loc.T("A captura de tela travou no computador remoto. Reiniciando...")));
                if (credits.CurrentCount < LinkPacer.FramesInFlight) credits.Release(); // o quadro da thread abandonada não volta
                StartVideo();
            }
        })
        { IsBackground = true, Name = "vigia" };
        var sound = new Thread(() => SoundLoop(Send, () => Volatile.Read(ref options).Audio, stop.Token))
        { IsBackground = true, Name = "som" };
        StartVideo();
        watchdog.Start();
        // Jogos escondem o cursor para ler só o movimento do mouse; quem controla muda de modo sozinho.
        var cursorWatch = new Thread(() =>
        {
            bool reported = false;
            int streak = 0;
            byte shape = 255;
            while (!stop.Token.WaitHandle.WaitOne(25))
            {
                // Quem controla vê o mesmo formato de cursor (seta, mãozinha, texto...) que está no computador remoto.
                byte now = CursorShape();
                if (now != 255 && now != shape) TrySend(Msg.CursorShape, [shape = now]);

                int level = GameCursor();
                bool hidden = level > 0;
                streak = hidden == reported ? 0 : streak + 1;
                // Cursor escondido e preso é inequívoco: liga em 50 ms. O resto (tela cheia) espera 250 ms; desligar leva 100 ms.
                if (streak < (hidden ? (level == 2 ? 2 : 10) : 4)) continue;
                reported = hidden;
                streak = 0;
                pacer.Game = hidden;
                if (hidden) Log?.Invoke(DescribeForeground());
                Log?.Invoke(Loc.T(hidden ? "Jogo detectado: mouse em modo relativo." : "Jogo encerrado: mouse em modo normal."));
                TrySend(Msg.GameCursor, [(byte)(hidden ? 1 : 0)]);
            }
        })
        { IsBackground = true, Name = "cursor" };
        cursorWatch.Start();
        sound.Start();
        try
        {
            while (!_stopped)
            {
                var (type, p) = Protocol.Read(stream, Protocol.MaxInputMessage);
                cover.KeepAlive();
                switch (type)
                {
                    case Msg.Options when p.Length == StreamOptions.Size:
                        var chosen = StreamOptions.Parse(p);
                        input.Target = ScreenCapture.BoundsOf(chosen.Screen);
                        Volatile.Write(ref options, chosen);
                        break;
                    case Msg.MouseMove when p.Length == 4:
                        input.MouseMove(U16(p, 0), U16(p, 2));
                        break;
                    case Msg.VideoMode when p.Length == 1:
                        Volatile.Write(ref videoMode, p[0] == 1 && Video.H264Encoder.Supported ? 1 : 0);
                        break;
                    case Msg.KeyRequest:
                        Volatile.Write(ref keyRequested, 1);
                        break;
                    case Msg.MouseDelta when p.Length == 4:
                        input.MouseDelta(BinaryPrimitives.ReadInt16LittleEndian(p), BinaryPrimitives.ReadInt16LittleEndian(p.AsSpan(2)));
                        break;
                    case Msg.MouseMode when p.Length == 1:
                        input.Relative = p[0] != 0;
                        break;
                    case Msg.MouseButton when p.Length == 9:
                        input.MouseMove(U16(p, 5), U16(p, 7));
                        input.MouseButton((MouseButtons)BinaryPrimitives.ReadInt32LittleEndian(p), p[4] != 0);
                        break;
                    case Msg.MouseWheel when p.Length == 7:
                        input.MouseMove(U16(p, 3), U16(p, 5));
                        input.Wheel(BinaryPrimitives.ReadInt16LittleEndian(p), p[2] != 0);
                        break;
                    case Msg.Key when p.Length == 6:
                        input.Key(U16(p, 0), U16(p, 2), p[4] != 0, p[5] != 0);
                        break;
                    case Msg.FrameAck:
                        pacer.Acked();
                        if (credits.CurrentCount < LinkPacer.FramesInFlight) credits.Release();
                        break;
                    case Msg.Ping:
                        Send(Msg.Pong, default);
                        break;
                    case Msg.SetPrivacy when p.Length == 1:
                        bool wanted = p[0] != 0;
                        // Assinar a janela leva alguns segundos; a sessão não pode parar para isso.
                        Task.Run(() =>
                        {
                            cover.Toggle(wanted); // vale só para esta sessão; a configuração do PC não muda
                        });
                        break;
                    case Msg.DragOut when p.Length == 4:
                        if (System.Windows.Application.Current is not { } windows) break;
                        input.MouseMove(U16(p, 0), U16(p, 2));
                        windows.Dispatcher.Invoke(() => DropCatcher.Catch(paths => Task.Run(() =>
                        {
                            var items = FileSender.Collect(paths);
                            if (items.Count == 0) return;
                            offered = items;
                            var offer = new byte[12];
                            BinaryPrimitives.WriteInt64LittleEndian(offer, items.Sum(i => i.Size));
                            BinaryPrimitives.WriteInt32LittleEndian(offer.AsSpan(8), items.Count);
                            TrySend(Msg.FileOffer, [.. offer, .. Encoding.UTF8.GetBytes(items[0].Name)]);
                        })));
                        // O botão é solto em seguida; a janela precisa estar pronta para receber.
                        Thread.Sleep(40);
                        input.Nudge();
                        Thread.Sleep(60);
                        break;
                    case Msg.FileAccept when p.Length == 1:
                        var accepted = Interlocked.Exchange(ref offered, null);
                        if (p[0] == 0) sending?.Cancel();
                        else if (accepted is not null)
                        {
                            var cancel = (sending = new CancellationTokenSource()).Token;
                            Task.Run(() =>
                            {
                                try { outgoing.Send(accepted, (_, _) => { }, cancel); }
                                catch (Exception e) when (e is OperationCanceledException or IOException or UnauthorizedAccessException)
                                {
                                    Log?.Invoke(Loc.F("Envio de arquivo interrompido: {0}", e.Message));
                                }
                                TrySend(Msg.FileDone, []);
                            });
                        }
                        break;
                    case Msg.FileResult when p.Length >= 1:
                        channel.Reply(p[0] != 0, Encoding.UTF8.GetString(p, 1, p.Length - 1));
                        break;
                    case Msg.ClipboardSync when p.Length == 1:
                        clipboard?.Dispose();
                        clipboard = null;
                        if (p[0] != 0 && System.Windows.Application.Current is { } app)
                            clipboard = new ClipboardSync(app.Dispatcher, data =>
                                copied = copied.ContinueWith(_ => TrySend(Msg.Clipboard, data), TaskScheduler.Default));
                        break;
                    case Msg.Clipboard:
                        clipboard?.Set(p);
                        break;
                    case Msg.FileBatch:
                        files.NewBatch();
                        break;
                    case Msg.FileStart:
                        files.Begin(p);
                        break;
                    case Msg.FileChunk:
                        files.Write(p);
                        break;
                    case Msg.FileCancel:
                        files.Cancel();
                        break;
                    case Msg.FileEnd:
                        var (saved, text) = files.End();
                        Log?.Invoke(Loc.F(saved ? "Arquivo recebido: {0}" : "Falha ao receber arquivo. {0}", text));
                        Send(Msg.FileResult, [(byte)(saved ? 1 : 0), .. Encoding.UTF8.GetBytes(text)]);
                        break;
                    default:
                        throw new InvalidDataException("Mensagem desconhecida.");
                }
            }
        }
        finally
        {
            stop.Cancel();
            client.Close();
            clipboard?.Dispose();
            cover.Dispose();
            input.ReleaseAll();
            // Nada aqui pode esperar para sempre: senão a sessão nunca termina e o PC fica "ocupado".
            video?.Join(2000);
            if (datagrams is not null) _udp?.Close(datagrams);
            sound.Join(1000); // o driver de áudio não pode segurar o fim da sessão
        }
    }

    private void SoundLoop(SendMessage send, Func<bool> wanted, CancellationToken stop)
    {
        while (!stop.WaitHandle.WaitOne(100))
        {
            if (!wanted()) continue;
            try { Audio.Capture(wanted, chunk => send(Msg.Sound, chunk), stop); }
            catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidCastException
                or IOException or ObjectDisposedException or InvalidOperationException)
            {
                if (stop.IsCancellationRequested) return;
                Log?.Invoke(Loc.F("Não foi possível transmitir o áudio: {0}", e.Message));
                stop.WaitHandle.WaitOne(3000);
            }
        }
    }

    private void VideoLoop(TcpClient client, SendMessage send, SemaphoreSlim credits, LinkPacer pacer,
        Func<StreamOptions> options,
        CancellationToken stop, VideoPulse pulse, Func<bool> useVideo, Func<bool> takeKeyRequest, Action<string> videoFailed,
        UdpSession? datagrams)
    {
        bool wasUdp = false;
        using var capture = new ScreenCapture();
        using var stream = new VideoStream();
        bool wasVideo = false, loggedVideo = false;
        var clock = new Stopwatch();
        bool unavailable = false;
        string method = "";
        // Quadros com qualidade reduzida são refeitos quando a tela para.
        bool blurry = false;
        var still = new Stopwatch();
        // Resumo a cada 5 s no registro: onde o tempo de cada quadro vai (quadros por segundo, captura, espera pela confirmação).
        var report = Stopwatch.StartNew();
        long frames = 0, grabTicks = 0, blockedTicks = 0, idleSince = Stopwatch.GetTimestamp();
        // Sem isto as esperas curtas arredondam para 15 ms e o vídeo não passa de 30 quadros.
        timeBeginPeriod(1);
        using var pause = new PrecisePause();
        try
        {
            while (!stop.IsCancellationRequested)
            {
                credits.Wait(stop);
                if (pacer.InFlight >= pacer.Window)
                {
                    credits.Release();
                    pause.Wait(1, stop);
                    continue;
                }
                blockedTicks += Stopwatch.GetTimestamp() - idleSince;
                clock.Restart();

                var current = options();
                byte quality = pacer.Quality(current.Quality);
                if (blurry && still.ElapsedMilliseconds > 400 && pacer.InFlight == 0)
                {
                    capture.Reset();
                    quality = current.Quality;
                    blurry = false;
                }
                // A confirmação do UAC e de alguns antivírus aparece numa área de trabalho à parte:
                // tentar capturar nela só trava ou devolve preto.
                if (SecureDesktopActive())
                {
                    if (!unavailable) Log?.Invoke(Loc.F("Área de trabalho segura ativa: {0}.", _desktopName));
                        send(Msg.Status, Encoding.UTF8.GetBytes(Loc.T("Tela indisponível: computador bloqueado ou aguardando confirmação de administrador.")));
                    unavailable = true;
                    credits.Release();
                    stop.WaitHandle.WaitOne(300);
                    continue;
                }
                byte[]? frame = null;
                bool video = useVideo();
                pacer.Video = video;
                if (video != wasVideo)
                {
                    capture.Reset();
                    stream.Reset();
                    wasVideo = video;
                }
                pulse.Since = Environment.TickCount64;
                pulse.Capturing = true;
                long grabStart = Stopwatch.GetTimestamp();
                try
                {
                    if (video)
                    {
                        try
                        {
                            // Ao trocar de TCP para UDP (ou ao contrário) quem assiste precisa de um quadro completo.
                            bool viaUdp = datagrams?.Active == true;
                            bool switched = viaUdp != wasUdp;
                            if (switched)
                            {
                                wasUdp = viaUdp;
                                Log?.Invoke(Loc.T(viaUdp ? "Vídeo por UDP." : "Vídeo por TCP."));
                            }
                            frame = stream.Next(capture, current, quality, takeKeyRequest() || switched);
                            if (frame is not null && !loggedVideo)
                            {
                                loggedVideo = true;
                                Log?.Invoke(Loc.F("Vídeo H.264 pelo codificador: {0}.", stream.Kind));
                            }
                        }
                        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException)
                        {
                            videoFailed(e.Message);
                            video = false;
                            loggedVideo = false;
                        }
                    }
                    else frame = capture.Capture(current, quality);
                    if (method != capture.Method) Log?.Invoke(Loc.F("Captura de tela: {0}.", method = capture.Method));
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException
                    or ArgumentException or AggregateException)
                {
                    // O Windows não permite capturar a tela de bloqueio nem o aviso do UAC.
                    if (!unavailable) Log?.Invoke(Loc.F("Captura de tela indisponível: {0}", e.Message));
                    if (!unavailable)
                        send(Msg.Status, Encoding.UTF8.GetBytes(Loc.T("Tela indisponível: computador bloqueado ou aguardando confirmação de administrador.")));
                    unavailable = true;
                    capture.Reset();
                    stop.WaitHandle.WaitOne(500);
                }
                finally
                {
                    pulse.Capturing = false;
                    grabTicks += Stopwatch.GetTimestamp() - grabStart;
                }
                if (stop.IsCancellationRequested) return; // thread abandonada que acabou de destravar

                if (frame is null)
                {
                    credits.Release();
                }
                else
                {
                    pacer.Sent();
                    if (video && wasUdp && datagrams is { Active: true }) datagrams.SendFrame(frame);
                    else send(video ? Msg.VideoFrame : Msg.Frame, frame);
                    frames++;
                    if (!video) blurry |= quality < current.Quality;
                    still.Restart();
                    unavailable = false;
                }

                if (report.ElapsedMilliseconds >= 5000)
                {
                    if (frames > 20)
                    {
                        double seconds = report.Elapsed.TotalSeconds, ms = 1000.0 / Stopwatch.Frequency;
                        Log?.Invoke(Loc.F("Transmissão: {0} quadros/s, captura e codificação {1} ms, espera pela confirmação {2} ms, janela {3}, qualidade -{4}.",
                            (frames / seconds).ToString("F0"), (grabTicks * ms / frames).ToString("F1"),
                            (blockedTicks * ms / frames).ToString("F1"), pacer.Window, pacer.Cut));
                    }
                    (frames, grabTicks, blockedTicks) = (0, 0, 0);
                    report.Restart();
                }
                pause.Wait(1000.0 / current.Fps - clock.Elapsed.TotalMilliseconds, stop);
                idleSince = Stopwatch.GetTimestamp();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            if (!stop.IsCancellationRequested) Log?.Invoke(Loc.F("Erro ao enviar a tela: {0}", e.Message));
            client.Close();
        }
        finally
        {
            timeEndPeriod(1);
        }
    }

    private const int CaptureLimitMs = 8000;

    // Qual programa está em primeiro plano e se ele tem mais privilégio que o MTDesk (aí o Windows bloqueia o mouse e o teclado).
    private static string DescribeForeground()
    {
        var window = GetForegroundWindow();
        GetWindowThreadProcessId(window, out uint pid);
        string name = "?";
        bool elevated = false;
        var process = OpenProcess(0x1000, false, pid);
        if (process != IntPtr.Zero)
        {
            try
            {
                var buffer = new System.Text.StringBuilder(260);
                int size = buffer.Capacity;
                if (QueryFullProcessImageName(process, 0, buffer, ref size)) name = System.IO.Path.GetFileName(buffer.ToString());
                if (OpenProcessToken(process, 8, out var token))
                {
                    try
                    {
                        int elevation = 0;
                        if (GetTokenInformation(token, 20, ref elevation, 4, out _)) elevated = elevation != 0;
                    }
                    finally { CloseHandle(token); }
                }
            }
            finally { CloseHandle(process); }
        }
        bool self = AdminMode.Active;
        string text = Loc.F("Em primeiro plano: {0} ({1}).", name, Loc.T(elevated ? "administrador" : "usuário comum"));
        if (elevated && !self) text += " " + Loc.T("O MTDesk deste computador não é administrador: o Windows pode bloquear o mouse e o teclado. Ative o modo administrador.");
        return text;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, System.Text.StringBuilder name, ref int size);
    [System.Runtime.InteropServices.DllImport("advapi32.dll")] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [System.Runtime.InteropServices.DllImport("advapi32.dll")] private static extern bool GetTokenInformation(IntPtr token, int kind, ref int info, int length, out int needed);

    private static readonly int[] SystemCursors = [32512, 32513, 32514, 32515, 32516, 32642, 32643, 32644, 32645, 32646, 32648, 32649, 32650, 32651];
    private static readonly IntPtr[] SystemHandles = SystemCursors.Select(id => LoadCursor(IntPtr.Zero, id)).ToArray();

    // Posição do cursor atual na lista dos cursores do Windows, ou 255 se for um desenhado pelo programa.
    private static byte CursorShape()
    {
        var info = new CursorInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf<CursorInfo>() };
        if (!GetCursorInfo(ref info) || (info.Flags & 1) == 0) return 255;
        int index = Array.IndexOf(SystemHandles, info.Cursor);
        return index < 0 ? (byte)255 : (byte)index;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr LoadCursor(IntPtr instance, int id);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetClipCursor(out WindowRect rect);

    // Cursor escondido e preso, ou janela em tela cheia sem moldura com o cursor escondido ou preso: é assim que os jogos pedem só o movimento do mouse.
    // 0: não é jogo; 1: janela em tela cheia com o cursor escondido ou preso; 2: cursor escondido e preso.
    private static int GameCursor()
    {
        var info = new CursorInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf<CursorInfo>() };
        if (!GetCursorInfo(ref info)) return 0;
        bool hidden = (info.Flags & 1) == 0;
        var all = System.Windows.Forms.SystemInformation.VirtualScreen;
        bool clipped = GetClipCursor(out var clip) && (clip.Right - clip.Left < all.Width || clip.Bottom - clip.Top < all.Height);
        // Cursor escondido e preso: o jogo pegou o mouse, mesmo em janela.
        if (hidden && clipped) return 2;
        // Cursor visível mas preso a uma área menor que a tela: alguns jogos fazem isso em vez de esconder.
        if (!hidden && !clipped) return 0;
        var window = GetForegroundWindow();
        if (window == IntPtr.Zero || (GetWindowLong(window, -16) & 0xC00000) == 0xC00000) return 0;
        var monitor = new MonitorInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(window, 2), ref monitor) || !GetWindowRect(window, out var rect)) return 0;
        return rect.Left <= monitor.Left && rect.Top <= monitor.Top && rect.Right >= monitor.Right && rect.Bottom >= monitor.Bottom ? 1 : 0;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size, Left, Top, Right, Bottom, WorkLeft, WorkTop, WorkRight, WorkBottom, Flags; }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct WindowRect { public int Left, Top, Right, Bottom; }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out WindowRect rect);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct CursorInfo { public int Size, Flags; public IntPtr Cursor; public int X, Y; }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CursorInfo info);

    // Marca quando a captura começou, para o vigia perceber que travou.
    private sealed class VideoPulse
    {
        public volatile bool Capturing;
        public long Since;
    }

    // Verdadeiro quando quem recebe o teclado e o mouse está numa área de trabalho que este programa não alcança.
    private static string _desktopName = "";

    private static bool SecureDesktopActive()
    {
        var desktop = OpenInputDesktop(0, false, 0x0001);
        if (desktop == IntPtr.Zero)
        {
            // Acesso negado é a área segura (UAC, bloqueio); qualquer outro erro não diz nada sobre a tela.
            int error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            _desktopName = $"erro {error}";
            return error == 5;
        }
        try
        {
            var name = new StringBuilder(256);
            bool read = GetUserObjectInformation(desktop, 2, name, name.Capacity * 2, out _);
            _desktopName = name.ToString();
            return read && !string.Equals(_desktopName, "Default", StringComparison.OrdinalIgnoreCase);
        }
        finally { CloseDesktop(desktop); }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)] private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool GetUserObjectInformation(IntPtr handle, int index, StringBuilder info, int length, out int needed);

    private delegate void SendMessage(Msg type, ReadOnlySpan<byte> payload);

    private sealed class HostFileChannel(Action<Msg, byte[]> send, CancellationToken disconnected) : IFileChannel
    {
        public event Action<bool, string>? FileResultReceived;
        public CancellationToken Disconnected => disconnected;
        public void Reply(bool ok, string text) => FileResultReceived?.Invoke(ok, text);
        public void Send(Msg type, byte[]? payload = null) => send(type, payload ?? []);

        public void SendChunk(byte[] chunk, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            send(Msg.FileChunk, chunk);
        }
    }

    [System.Runtime.InteropServices.DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint milliseconds);
    [System.Runtime.InteropServices.DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint milliseconds);

    private static ushort U16(byte[] data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset));
}
