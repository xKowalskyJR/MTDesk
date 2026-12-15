using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;

namespace MTDesk.Client;

public sealed class RemoteConnection : IDisposable, IFileChannel
{
    private readonly TcpClient _client;
    private readonly SslStream _stream;
    private readonly BlockingCollection<(Msg Type, byte[] Payload)> _outgoing = new();
    private readonly SemaphoreSlim _bulk = new(4);
    private readonly CancellationTokenSource _closed = new();
    private System.Threading.Timer? _ping;
    private volatile UdpVideoClient? _udp;
    private volatile bool _disposed;
    private bool _started;
    private long _received, _sent, _pingAt;
    private readonly DateTime _startedAt = DateTime.Now;

    // Medidas para o menu de diagnóstico.
    public event Action<double>? LatencyMeasured;
    public long BytesReceived => Interlocked.Read(ref _received);
    public long BytesSent => Interlocked.Read(ref _sent);
    public TimeSpan Elapsed => DateTime.Now - _startedAt;
    public string VideoTransport => _udp?.Receiving == true ? "UDP" : "TCP";
    public string Security => $"{_stream.SslProtocol}, {_stream.NegotiatedCipherSuite}";
    public string RemoteEndpoint => _client.Client.RemoteEndPoint?.ToString() ?? "";
    public string LocalEndpoint => _client.Client.LocalEndPoint?.ToString() ?? "";

    public event Action<byte[]>? FrameReceived;
    public event Action<byte[]>? VideoReceived;
    public event Action<byte[]>? WallpaperReceived;
    public event Action<bool>? VideoModeReceived;
    public event Action<string>? StatusReceived;
    public event Action<string>? ScreensReceived;
    public event Action<byte[]>? SoundReceived;
    public event Action<PrivacyState>? PrivacyReceived;
    public event Action<HostFeatures>? FeaturesReceived;
    public event Action<byte[]>? ClipboardReceived;
    public event Action<bool>? GameCursorReceived;
    public event Action<byte>? CursorShapeReceived;
    public event Action<bool, string>? FileResultReceived;
    public event Action<string>? Closed;
    // Arquivos vindos do outro computador; as partes chegam na thread de leitura, em ordem.
    public event Action<long, int, string>? FileOffered;
    public event Action<Msg, byte[]>? FilePartReceived;

    // Cancelado quando não há mais como enviar nada.
    public CancellationToken Disconnected => _closed.Token;

    private RemoteConnection(TcpClient client, SslStream stream)
    {
        _client = client;
        _stream = stream;
    }

    public static async Task<RemoteConnection> ConnectAsync(string host, int port, string password)
    {
        var client = new TcpClient(AddressFamily.InterNetwork);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            try { await client.ConnectAsync(host, port, timeout.Token); }
            catch (Exception e) when (e is OperationCanceledException or SocketException)
            {
                throw new IOException(Loc.T("O computador remoto não respondeu. Verifique o endereço IP, a rede, o firewall e se o acesso está permitido nele."));
            }
            client.NoDelay = true;
            client.ReceiveTimeout = client.SendTimeout = 10_000;
            return await Task.Run(() => Authenticate(client, password));
        }
        catch
        {
            client.Close();
            throw;
        }
    }

    private static RemoteConnection Authenticate(TcpClient client, string password)
    {
        // O certificado é autoassinado. A identidade do outro PC é conferida pela prova de senha,
        // que inclui o hash do certificado.
        var stream = new SslStream(client.GetStream(), false, (_, _, _, _) => true);

        (Msg Type, byte[] Payload) hello;
        try
        {
            stream.AuthenticateAsClient(new SslClientAuthenticationOptions
            {
                TargetHost = "MTDesk",
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            });
            hello = Protocol.Read(stream, Protocol.MaxHandshakeMessage);
        }
        catch (Exception e) when (e is IOException or AuthenticationException)
        {
            throw new IOException(Loc.T("O computador remoto encerrou a conexão. Verifique se ambos estão na mesma rede e na mesma versão do MTDesk."));
        }
        if (hello.Type == Msg.AuthResult) throw Refused(hello.Payload);

        int expected = Protocol.Magic.Length + Protocol.SaltSize + Protocol.NonceSize;
        if (hello.Type != Msg.Hello || hello.Payload.Length != expected || !hello.Payload.AsSpan(0, 4).SequenceEqual(Protocol.Magic))
            throw new IOException(Loc.T("O computador remoto não está executando uma versão compatível do MTDesk."));

        var certificateHash = stream.RemoteCertificate!.GetCertHash(HashAlgorithmName.SHA256);
        var salt = hello.Payload[4..(4 + Protocol.SaltSize)];
        var serverNonce = hello.Payload[(4 + Protocol.SaltSize)..];
        var clientNonce = RandomNumberGenerator.GetBytes(Protocol.NonceSize);
        var key = Protocol.DeriveKey(password, salt);
        Protocol.Write(stream, Msg.Auth,
            [.. clientNonce, .. Protocol.Proof(key, "client", certificateHash, serverNonce, clientNonce)]);

        var (type, result) = Protocol.Read(stream, Protocol.MaxHandshakeMessage);
        if (type != Msg.AuthResult || result.Length < 1) throw new IOException(Loc.T("Resposta inesperada do computador remoto."));
        if (result[0] != (byte)AuthStatus.Ok) throw Refused(result);
        if (!CryptographicOperations.FixedTimeEquals(
                result.AsSpan(1), Protocol.Proof(key, "server", certificateHash, clientNonce, serverNonce)))
            throw new IOException(Loc.T("Não foi possível validar a identidade do computador remoto."));

        return new RemoteConnection(client, stream);
    }

    private static IOException Refused(byte[] result)
    {
        var status = result.Length > 0 ? (AuthStatus)result[0] : 0;
        return new ConnectionRefusedException(status, Loc.T(status switch
        {
            AuthStatus.WrongPassword => "Senha incorreta.",
            AuthStatus.Locked => "Muitas tentativas incorretas. Aguarde 5 minutos.",
            AuthStatus.Busy => "Já existe uma conexão ativa nesse computador.",
            _ => "Conexão recusada.",
        }));
    }

    public void Start()
    {
        _started = true;
        new Thread(ReadLoop) { IsBackground = true, Name = "receive" }.Start();
        new Thread(WriteLoop) { IsBackground = true, Name = "send" }.Start();
        _ping = new System.Threading.Timer(_ =>
        {
            Interlocked.Exchange(ref _pingAt, System.Diagnostics.Stopwatch.GetTimestamp());
            Send(Msg.Ping);
        }, null, 1000, 1000);
    }

    // Somente visualização: nada do teclado nem do mouse vai para o outro PC.
    public volatile bool InputBlocked;

    public void Send(Msg type, byte[]? payload = null)
    {
        if (_disposed) return;
        if (InputBlocked && type is Msg.MouseMove or Msg.MouseButton or Msg.MouseWheel or Msg.Key or Msg.MouseDelta) return;
        if (type == Msg.FrameAck && UdpVideoClient.Delivering && _udp is { } udp)
        {
            udp.AckCurrent();
            return;
        }
        if (type is Msg.MouseMove or Msg.MouseDelta && payload is { Length: 4 } && _udp is { InputReady: true } mouse)
        {
            if (type == Msg.MouseMove) mouse.SendMove(BitConverter.ToUInt16(payload, 0), BitConverter.ToUInt16(payload, 2));
            else mouse.SendDelta(BitConverter.ToInt16(payload, 0), BitConverter.ToInt16(payload, 2));
            return;
        }
        try { _outgoing.Add((type, payload ?? [])); }
        catch (InvalidOperationException) { }
    }

    // Poucos pedaços de arquivo na fila por vez, para o mouse e o teclado não esperarem o envio.
    public void SendChunk(byte[] chunk, CancellationToken cancel)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel, _closed.Token);
        _bulk.Wait(linked.Token);
        Send(Msg.FileChunk, chunk);
    }

    private void ReadLoop()
    {
        try
        {
            while (!_disposed)
            {
                var (type, payload) = Protocol.Read(_stream, Protocol.MaxFrameMessage);
                Interlocked.Add(ref _received, payload.Length + 5);
                if (type == Msg.Pong)
                {
                    long sent = Interlocked.Exchange(ref _pingAt, 0);
                    if (sent != 0) LatencyMeasured?.Invoke(System.Diagnostics.Stopwatch.GetElapsedTime(sent).TotalMilliseconds);
                }
                else if (type == Msg.Frame) FrameReceived?.Invoke(payload);
                else if (type == Msg.VideoFrame) VideoReceived?.Invoke(payload);
                else if (type == Msg.Wallpaper && payload.Length <= 2_000_000) WallpaperReceived?.Invoke(payload);
                else if (type == Msg.UdpOffer && payload.Length == 2 + UdpWire.KeySize) StartUdp(payload);
                else if (type == Msg.VideoMode && payload.Length == 1) VideoModeReceived?.Invoke(payload[0] == 1);
                else if (type == Msg.Status) StatusReceived?.Invoke(Encoding.UTF8.GetString(payload));
                else if (type == Msg.Screens) ScreensReceived?.Invoke(Encoding.UTF8.GetString(payload));
                else if (type == Msg.Sound) SoundReceived?.Invoke(payload);
                else if (type == Msg.Privacy && payload.Length == 1) PrivacyReceived?.Invoke((PrivacyState)payload[0]);
                else if (type == Msg.CursorShape && payload.Length == 1) CursorShapeReceived?.Invoke(payload[0]);
                else if (type == Msg.GameCursor && payload.Length == 1) GameCursorReceived?.Invoke(payload[0] != 0);
                else if (type == Msg.Features && payload.Length >= 1) FeaturesReceived?.Invoke((HostFeatures)payload[0]);
                else if (type == Msg.Clipboard && payload.Length <= Protocol.MaxClipboard) ClipboardReceived?.Invoke(payload);
                else if (type == Msg.FileResult && payload.Length >= 1)
                    FileResultReceived?.Invoke(payload[0] != 0, Encoding.UTF8.GetString(payload, 1, payload.Length - 1));
                else if (type == Msg.FileOffer && payload.Length > 12)
                    FileOffered?.Invoke(BinaryPrimitives.ReadInt64LittleEndian(payload),
                        BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(8)), Encoding.UTF8.GetString(payload, 12, payload.Length - 12));
                else if (type is Msg.FileBatch or Msg.FileStart or Msg.FileChunk or Msg.FileEnd or Msg.FileCancel or Msg.FileDone)
                    FilePartReceived?.Invoke(type, payload);
            }
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or InvalidDataException)
        {
            _closed.Cancel();
            _outgoing.CompleteAdding(); // sem isto a thread de envio e o socket ficam abertos até fechar a janela
            if (!_disposed) Closed?.Invoke(Loc.T("A conexão foi perdida ou encerrada pelo computador remoto."));
        }
    }

    // O vídeo passa a vir por UDP assim que o outro computador confirmar que recebe; antes disso continua no TCP.
    private void StartUdp(byte[] offer)
    {
        if (_udp is not null || _client.Client.RemoteEndPoint is not IPEndPoint remote) return;
        try
        {
            int port = BinaryPrimitives.ReadUInt16LittleEndian(offer);
            _udp = new UdpVideoClient(new IPEndPoint(remote.Address, port), offer[2..],
                data => VideoReceived?.Invoke(data), size => Interlocked.Add(ref _received, size), Log.Write);
        }
        catch (Exception e) when (e is SocketException or ArgumentException or System.Security.Cryptography.CryptographicException)
        {
            Log.Write($"UDP indisponível: {e.Message}");
        }
    }

    private static byte[] SumDelta(byte[] a, byte[] b)
    {
        int x = Math.Clamp(BitConverter.ToInt16(a, 0) + BitConverter.ToInt16(b, 0), short.MinValue, short.MaxValue);
        int y = Math.Clamp(BitConverter.ToInt16(a, 2) + BitConverter.ToInt16(b, 2), short.MinValue, short.MaxValue);
        return [.. BitConverter.GetBytes((short)x), .. BitConverter.GetBytes((short)y)];
    }

    private void WriteLoop()
    {
        try
        {
            foreach (var item in _outgoing.GetConsumingEnumerable())
            {
                var (type, payload) = item;
                // Com a rede atrasada, só a última posição do mouse interessa.
                // No modo jogo os movimentos relativos são somados, nunca descartados.
                while (type is Msg.MouseMove or Msg.MouseDelta && _outgoing.TryTake(out var next))
                {
                    if (type == Msg.MouseDelta && next.Type == Msg.MouseDelta) payload = SumDelta(payload, next.Payload);
                    else
                    {
                        if (next.Type != type || type == Msg.MouseDelta) Write(type, payload);
                        payload = next.Payload;
                        type = next.Type;
                    }
                }
                Write(type, payload);
            }
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or InvalidOperationException)
        {
        }
        finally
        {
            _client.Close();
            _closed.Cancel();
            _udp?.Dispose();
        }
    }

    private void Write(Msg type, byte[] payload)
    {
        Protocol.Write(_stream, type, payload);
        Interlocked.Add(ref _sent, payload.Length + 5);
        if (type == Msg.FileChunk) _bulk.Release();
    }

    // O socket é fechado pela thread de envio, depois de esvaziar a fila (teclas soltas inclusive).
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _ping?.Dispose();
        _udp?.Dispose();
        _outgoing.CompleteAdding();
        if (!_started) _client.Close(); // sem as threads, ninguém mais fecharia o socket
    }
}

// O computador remoto respondeu, mas recusou o acesso.
public sealed class ConnectionRefusedException(AuthStatus status, string message) : IOException(message)
{
    public AuthStatus Status { get; } = status;
}
