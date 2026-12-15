using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace MTDesk.Host;

// Recebe os datagramas da sessão atual. Só há uma sessão por vez.
public sealed class UdpHost : IDisposable
{
    private readonly Socket _socket;
    private volatile UdpSession? _session;
    private volatile bool _closed;

    public int Port { get; }

    public UdpHost(int port)
    {
        _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            _socket.Bind(new IPEndPoint(IPAddress.Any, port));
            _socket.ReceiveBufferSize = 1 << 20;
            _socket.SendBufferSize = 4 << 20;
            UdpWire.IgnoreResets(_socket);
        }
        catch
        {
            _socket.Dispose();
            throw;
        }
        Port = port;
        new Thread(Receive) { IsBackground = true, Name = "udp-host" }.Start();
    }

    public UdpSession Open(IPAddress peer, InputInjector input, Action acked, Action keyRequested)
    {
        var session = new UdpSession(_socket, peer, input, acked, keyRequested);
        _session = session;
        return session;
    }

    public void Close(UdpSession session)
    {
        if (ReferenceEquals(_session, session)) _session = null;
        session.Dispose();
    }

    private void Receive()
    {
        var buffer = new byte[2048];
        while (!_closed)
        {
            try
            {
                EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                int length = _socket.ReceiveFrom(buffer, ref from);
                _session?.Handle(buffer.AsSpan(0, length), (IPEndPoint)from);
            }
            catch (SocketException)
            {
                if (_closed) return;
            }
            catch (ObjectDisposedException) { return; }
        }
    }

    public void Dispose()
    {
        _closed = true;
        _session?.Dispose();
        _socket.Dispose();
    }
}

// O vídeo de uma sessão. Os quadros viram datagramas de ~1,1 KB, mandados em ritmo para não estourar a fila do roteador.
// Pacotes perdidos são reenviados quando quem assiste pede.
public sealed class UdpSession : IDisposable
{
    private const int Ring = 8192;
    private const int GroupSize = 8;
    private const double GroupPauseMs = 0.4;
    private const long LivenessMs = 2000, StuckMs = 300;

    private readonly Socket _socket;
    private readonly IPAddress _peer;
    private readonly UdpCipher _cipher;
    private readonly Action _acked, _keyRequested;
    private readonly InputInjector _input;
    private int _inputX, _inputY;
    private readonly byte[][] _ring = new byte[Ring][];
    private readonly BlockingCollection<(uint Id, byte[] Frame)> _queue = new(8);
    private readonly Queue<(uint Id, long At)> _outstanding = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Thread _sender;
    private volatile IPEndPoint? _remote;
    private long _lastGood, _lastClient, _counter, _retransmitted;
    private uint _nextFrame;

    public byte[] Key { get; } = System.Security.Cryptography.RandomNumberGenerator.GetBytes(UdpWire.KeySize);
    public long Retransmitted => Interlocked.Read(ref _retransmitted);

    // Verdadeiro quando o outro lado está recebendo os datagramas: só então o vídeo sai por aqui.
    public bool Active => _remote is not null && Environment.TickCount64 - Interlocked.Read(ref _lastGood) < LivenessMs;

    internal UdpSession(Socket socket, IPAddress peer, InputInjector input, Action acked, Action keyRequested)
    {
        _input = input;
        _socket = socket;
        _peer = peer;
        _acked = acked;
        _keyRequested = keyRequested;
        _cipher = new UdpCipher(Key);
        _sender = new Thread(Run) { IsBackground = true, Name = "udp-send" };
        _sender.Start();
    }

    // O quadro entra na fila e sai pela thread de envio; a confirmação volta por Handle.
    public void SendFrame(byte[] frame)
    {
        uint id;
        lock (_outstanding)
        {
            id = _nextFrame++;
            _outstanding.Enqueue((id, Environment.TickCount64));
        }
        try
        {
            if (!_queue.TryAdd((id, frame))) Release(id);
        }
        catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException) { }
    }

    private void Run()
    {
        using var pause = new PrecisePause();
        long lastBeacon = 0;
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                bool got = _queue.TryTake(out var item, 50, _stop.Token);
                long now = Environment.TickCount64;
                if (_remote is { } remote && now - lastBeacon >= 250)
                {
                    lastBeacon = now;
                    Transmit(remote, UdpWire.Beacon, [(byte)(Active ? 1 : 0)]);
                }
                if (!Active)
                {
                    Release(uint.MaxValue, true);
                    continue;
                }
                ExpireStuck(now);
                if (got) SendPackets(item.Id, item.Frame, pause);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
    }

    private void SendPackets(uint id, byte[] frame, PrecisePause pause)
    {
        if (_remote is not { } remote) return;
        int count = (frame.Length + UdpWire.Chunk - 1) / UdpWire.Chunk;
        byte key = frame.Length > 4 ? frame[4] : (byte)0;
        Span<byte> plain = stackalloc byte[UdpWire.DataHeader + UdpWire.Chunk];
        for (int i = 0; i < count; i++)
        {
            int offset = i * UdpWire.Chunk, length = Math.Min(UdpWire.Chunk, frame.Length - offset);
            BinaryPrimitives.WriteUInt32LittleEndian(plain, id);
            BinaryPrimitives.WriteUInt16LittleEndian(plain[4..], (ushort)i);
            BinaryPrimitives.WriteUInt16LittleEndian(plain[6..], (ushort)count);
            plain[8] = key;
            frame.AsSpan(offset, length).CopyTo(plain[UdpWire.DataHeader..]);
            Transmit(remote, UdpWire.Data, plain[..(UdpWire.DataHeader + length)]);
            if (i % GroupSize == GroupSize - 1 && i < count - 1) pause.Wait(GroupPauseMs, _stop.Token);
        }
    }

    private void Transmit(IPEndPoint remote, byte type, ReadOnlySpan<byte> plain)
    {
        long seq = ++_counter;
        var packet = _cipher.Seal(type, seq, plain);
        _ring[seq % Ring] = packet;
        try { _socket.SendTo(packet, remote); }
        catch (SocketException) { }
    }

    internal void Handle(ReadOnlySpan<byte> packet, IPEndPoint from)
    {
        if (!from.Address.Equals(_peer)) return;
        Span<byte> plain = stackalloc byte[1500];
        int length = _cipher.Open(packet, out byte type, out long counter, plain);
        if (length < 0) return;
        if (counter <= Interlocked.Read(ref _lastClient)) return;
        Interlocked.Exchange(ref _lastClient, counter);
        switch (type)
        {
            case UdpWire.Hello when length >= 5:
                _remote = from;
                if ((plain[4] & 1) != 0) Interlocked.Exchange(ref _lastGood, Environment.TickCount64);
                Acknowledge(BinaryPrimitives.ReadUInt32LittleEndian(plain));
                break;
            case UdpWire.Ack when length >= 4:
                Acknowledge(BinaryPrimitives.ReadUInt32LittleEndian(plain));
                break;
            case UdpWire.Nack:
                Resend(plain[..length], from);
                break;
            case UdpWire.KeyRequest:
                _keyRequested();
                break;
            case UdpWire.MouseMove when length >= 4:
                _input.MouseMove(BinaryPrimitives.ReadUInt16LittleEndian(plain), BinaryPrimitives.ReadUInt16LittleEndian(plain[2..]));
                break;
            case UdpWire.MouseDelta when length >= 8:
                MoveBy(BinaryPrimitives.ReadInt32LittleEndian(plain), BinaryPrimitives.ReadInt32LittleEndian(plain[4..]));
                break;
        }
    }

    // O cliente manda o total acumulado do movimento: um datagrama perdido não perde movimento, o seguinte o recupera.
    private void MoveBy(int totalX, int totalY)
    {
        int dx = unchecked(totalX - _inputX), dy = unchecked(totalY - _inputY);
        (_inputX, _inputY) = (totalX, totalY);
        if (Math.Abs(dx) > 8192 || Math.Abs(dy) > 8192) return; // salto absurdo: só ressincroniza
        while (dx != 0 || dy != 0)
        {
            short stepX = (short)Math.Clamp(dx, short.MinValue, short.MaxValue), stepY = (short)Math.Clamp(dy, short.MinValue, short.MaxValue);
            _input.MouseDelta(stepX, stepY);
            dx -= stepX;
            dy -= stepY;
        }
    }

    private void Resend(ReadOnlySpan<byte> list, IPEndPoint to)
    {
        for (int i = 0; i + 4 <= list.Length; i += 4)
        {
            uint seq = BinaryPrimitives.ReadUInt32LittleEndian(list[i..]);
            var packet = _ring[seq % Ring];
            if (packet is null || (uint)BinaryPrimitives.ReadInt64LittleEndian(packet.AsSpan(1)) != seq) continue;
            try { _socket.SendTo(packet, to); }
            catch (SocketException) { }
            Interlocked.Increment(ref _retransmitted);
        }
    }

    // A confirmação vale para todos os quadros até o número recebido.
    private void Acknowledge(uint id)
    {
        int released = 0;
        lock (_outstanding)
        {
            while (_outstanding.Count > 0 && (int)(id - _outstanding.Peek().Id) >= 0)
            {
                _outstanding.Dequeue();
                released++;
            }
        }
        for (int i = 0; i < released; i++) _acked();
    }

    private void Release(uint id, bool all = false)
    {
        int released = 0;
        lock (_outstanding)
        {
            while (_outstanding.Count > 0 && (all || (int)(id - _outstanding.Peek().Id) >= 0))
            {
                _outstanding.Dequeue();
                released++;
            }
        }
        for (int i = 0; i < released; i++) _acked();
    }

    // Quadro sem resposta há muito tempo: foi perdido de vez. Libera a vaga e pede um quadro completo.
    private void ExpireStuck(long now)
    {
        bool expired = false;
        lock (_outstanding)
            while (_outstanding.Count > 0 && now - _outstanding.Peek().At > StuckMs)
            {
                _outstanding.Dequeue();
                expired = true;
                _acked();
            }
        if (expired) _keyRequested();
    }

    public void Dispose()
    {
        _stop.Cancel();
        _queue.CompleteAdding();
        Release(uint.MaxValue, true);
        _cipher.Dispose();
    }
}
