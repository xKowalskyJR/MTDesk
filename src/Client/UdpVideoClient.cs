using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using MTDesk.Host;

namespace MTDesk.Client;

// Recebe o vídeo por UDP: remonta os quadros, pede de volta os pacotes perdidos e entrega os quadros em ordem.
// Quadro que não completa a tempo é descartado e um quadro completo é pedido, em vez de a imagem esperar a rede.
public sealed class UdpVideoClient : IDisposable
{
    private const long StallMs = 45, FirstNackMs = 3, NackEveryMs = 15, GiveUpMs = 400;
    private const int MaxTries = 5, MaxAhead = 64, MaxGap = 2000;

    private sealed class Partial
    {
        public byte[] Buffer = [];
        public bool[] Got = [];
        public int Count, Received, LastLength;
        public bool Key;
        public long First, Last, BaseSeq = -1;
        public bool Complete => Received == Count;
    }

    private sealed class Miss
    {
        public long First, Last;
        public int Tries;
    }

    private readonly Socket _socket;
    private readonly UdpCipher _cipher;
    private readonly Action<byte[]> _deliver;
    private readonly Action<int> _counted;
    private readonly Action<string> _log;
    private readonly CancellationTokenSource _stop = new();
    private readonly BlockingCollection<(uint Id, byte[] Data)> _ready = new();
    private readonly Dictionary<uint, Partial> _frames = new();
    private readonly Dictionary<uint, Miss> _missing = new();
    private readonly object _sync = new(), _ackSync = new(), _inputSync = new();
    private int _inputX, _inputY;
    private long _hostActive;

    private uint _next, _high, _ack, _current;
    private bool _started, _haveSeq, _needKey = true, _hasAck;
    private long _stallSince, _lastHost, _counter, _lastKey;
    private long _packets, _requests, _dropped, _recovered;

    // Verdadeiro na thread que entrega o quadro: a confirmação dele sai por aqui, não pelo TCP.
    [ThreadStatic] private static bool _delivering;
    public static bool Delivering => _delivering;

    public UdpVideoClient(IPEndPoint host, byte[] key, Action<byte[]> deliver, Action<int> counted, Action<string> log)
    {
        _deliver = deliver;
        _counted = counted;
        _log = log;
        _cipher = new UdpCipher(key);
        _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            _socket.ReceiveBufferSize = 4 << 20;
            UdpWire.IgnoreResets(_socket);
            _socket.Connect(host);
        }
        catch
        {
            _socket.Dispose();
            throw;
        }
        new Thread(Receive) { IsBackground = true, Name = "udp-receive" }.Start();
        new Thread(Deliver) { IsBackground = true, Name = "udp-video" }.Start();
        new Thread(Tick) { IsBackground = true, Name = "udp-timer" }.Start();
    }

    // O host recebe nossos datagramas e nós os dele: o mouse pode ir por aqui.
    public bool InputReady => Receiving && Interlocked.Read(ref _hostActive) == 1;

    public void SendMove(ushort x, ushort y)
    {
        Span<byte> plain = stackalloc byte[4];
        BinaryPrimitives.WriteUInt16LittleEndian(plain, x);
        BinaryPrimitives.WriteUInt16LittleEndian(plain[2..], y);
        Transmit(UdpWire.MouseMove, plain);
    }

    public void SendDelta(short dx, short dy)
    {
        Span<byte> plain = stackalloc byte[8];
        lock (_inputSync)
        {
            _inputX += dx;
            _inputY += dy;
            BinaryPrimitives.WriteInt32LittleEndian(plain, _inputX);
            BinaryPrimitives.WriteInt32LittleEndian(plain[4..], _inputY);
            Transmit(UdpWire.MouseDelta, plain);
        }
    }

    public bool Receiving => Environment.TickCount64 - Interlocked.Read(ref _lastHost) < 1500 && Interlocked.Read(ref _lastHost) != 0;

    // Chamado quando o quadro que está sendo entregue foi tratado (mostrado ou descartado).
    public void AckCurrent()
    {
        Acknowledge(_current);
        SendAck();
    }

    private void Acknowledge(uint id)
    {
        lock (_ackSync)
            if (!_hasAck || (int)(id - _ack) > 0)
            {
                _ack = id;
                _hasAck = true;
            }
    }

    private void SendAck()
    {
        uint ack;
        lock (_ackSync)
        {
            if (!_hasAck) return;
            ack = _ack;
        }
        Span<byte> plain = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(plain, ack);
        Transmit(UdpWire.Ack, plain);
    }

    private void Transmit(byte type, ReadOnlySpan<byte> plain)
    {
        try { _socket.Send(_cipher.Seal(type, Interlocked.Increment(ref _counter), plain)); }
        catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
    }

    private void Receive()
    {
        var buffer = new byte[2048];
        var plain = new byte[1500];
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                int length = _socket.Receive(buffer);
                int size = _cipher.Open(buffer.AsSpan(0, length), out byte type, out long seq, plain);
                if (size < 0 || !UdpWire.FromHost(type)) continue;
                _counted(length);
                OnPacket(type, (uint)seq, plain.AsSpan(0, size), Environment.TickCount64);
            }
            catch (SocketException)
            {
                if (_stop.IsCancellationRequested) return;
            }
            catch (ObjectDisposedException) { return; }
        }
    }

    private void OnPacket(byte type, uint seq, ReadOnlySpan<byte> plain, long now)
    {
        lock (_sync)
        {
            Interlocked.Exchange(ref _lastHost, now);
            Interlocked.Increment(ref _packets);
            Track(seq, now);
            if (type == UdpWire.Data && plain.Length > UdpWire.DataHeader) Store(seq, plain, now);
            else if (type == UdpWire.Beacon && plain.Length >= 1) Interlocked.Exchange(ref _hostActive, plain[0]);
            Advance(now);
        }
    }

    private void Track(uint seq, long now)
    {
        if (!_haveSeq)
        {
            (_haveSeq, _high) = (true, seq);
            return;
        }
        int gap = (int)(seq - _high);
        if (gap > 0)
        {
            if (gap > MaxGap)
            {
                _missing.Clear();
                Restart();
            }
            else
                for (uint m = _high + 1; m != seq; m++) _missing[m] = new Miss { First = now };
            _high = seq;
        }
        else if (_missing.Remove(seq)) Interlocked.Increment(ref _recovered);
    }

    private void Store(uint seq, ReadOnlySpan<byte> plain, long now)
    {
        uint id = BinaryPrimitives.ReadUInt32LittleEndian(plain);
        int index = BinaryPrimitives.ReadUInt16LittleEndian(plain[4..]), count = BinaryPrimitives.ReadUInt16LittleEndian(plain[6..]);
        var chunk = plain[UdpWire.DataHeader..];
        if (count < 1 || count > 8192 || index >= count || chunk.Length > UdpWire.Chunk || (chunk.Length != UdpWire.Chunk && index != count - 1)) return;

        if (!_started)
        {
            (_started, _next) = (true, id);
        }
        int ahead = (int)(id - _next);
        if (ahead < 0) return;
        if (ahead > MaxAhead)
        {
            Restart();
            (_started, _next) = (true, id);
        }
        if (!_frames.TryGetValue(id, out var frame))
        {
            frame = new Partial
            {
                Count = count,
                Buffer = ArrayPool<byte>.Shared.Rent(count * UdpWire.Chunk),
                Got = new bool[count],
                First = now,
                Last = now,
                Key = plain[8] != 0,
            };
            _frames[id] = frame;
        }
        if (frame.Count != count || frame.Got[index]) return;
        frame.Got[index] = true;
        frame.Received++;
        frame.Last = now;
        frame.BaseSeq = seq - index;
        chunk.CopyTo(frame.Buffer.AsSpan(index * UdpWire.Chunk));
        if (index == count - 1) frame.LastLength = chunk.Length;
    }

    private void Restart()
    {
        foreach (var frame in _frames.Values) ArrayPool<byte>.Shared.Return(frame.Buffer);
        _frames.Clear();
        _started = false;
        _needKey = true;
        _stallSince = 0;
    }

    // Entrega os quadros completos na ordem. Se o próximo demora demais, ele é descartado.
    private void Advance(long now)
    {
        while (_started)
        {
            if (_frames.TryGetValue(_next, out var frame) && frame.Complete)
            {
                _frames.Remove(_next);
                uint id = _next++;
                _stallSince = 0;
                int total = (frame.Count - 1) * UdpWire.Chunk + frame.LastLength;
                bool key = frame.Key;
                byte[] data = frame.Buffer.AsSpan(0, total).ToArray();
                ArrayPool<byte>.Shared.Return(frame.Buffer);
                if (_needKey && !key)
                {
                    Skipped(id);
                    continue;
                }
                _needKey = false;
                _ready.Add((id, data));
                continue;
            }
            // Quadro incompleto: conta o tempo desde o último pacote dele. Quadro que nem começou a chegar: desde que apareceu um mais novo.
            long since;
            if (frame is not null) since = frame.Last;
            else
            {
                if (_frames.Count == 0)
                {
                    _stallSince = 0;
                    return;
                }
                if (_stallSince == 0) _stallSince = now;
                since = _stallSince;
            }
            if (now - since < StallMs) return;

            if (frame is not null) ArrayPool<byte>.Shared.Return(frame.Buffer);
            _frames.Remove(_next);
            Skipped(_next++);
            _stallSince = 0;
            _needKey = true;
            Interlocked.Increment(ref _dropped);
        }
    }

    private void Skipped(uint id)
    {
        Acknowledge(id);
        _skippedAck = true;
    }

    private volatile bool _skippedAck;

    private void Deliver()
    {
        try
        {
            foreach (var (id, data) in _ready.GetConsumingEnumerable(_stop.Token))
            {
                _current = id;
                _delivering = true;
                try { _deliver(data); }
                catch (Exception e) when (e is not OperationCanceledException) { _log($"UDP: erro ao entregar o quadro: {e.Message}"); }
                finally { _delivering = false; }
            }
        }
        catch (OperationCanceledException) { }
    }

    private void Tick()
    {
        using var pause = new PrecisePause();
        long lastHello = 0, lastReport = Environment.TickCount64;
        var list = new List<uint>();
        var drop = new List<uint>();
        Span<byte> plain = stackalloc byte[1500];
        while (!_stop.IsCancellationRequested)
        {
            pause.Wait(2, _stop.Token);
            long now = Environment.TickCount64;
            list.Clear();
            drop.Clear();
            bool wantKey;
            lock (_sync)
            {
                Advance(now);
                ExpandIncomplete(now);
                foreach (var (seq, miss) in _missing)
                {
                    if (now - miss.First > GiveUpMs || miss.Tries >= MaxTries) { drop.Add(seq); continue; }
                    if (now - miss.First < FirstNackMs || (miss.Tries > 0 && now - miss.Last < NackEveryMs) || list.Count >= 300) continue;
                    miss.Tries++;
                    miss.Last = now;
                    list.Add(seq);
                }
                foreach (var seq in drop) _missing.Remove(seq);
                wantKey = _needKey && now - _lastKey > 300;
                if (wantKey) _lastKey = now;
            }

            if (_skippedAck)
            {
                _skippedAck = false;
                SendAck();
            }
            if (list.Count > 0)
            {
                Interlocked.Add(ref _requests, list.Count);
                for (int i = 0; i < list.Count; i += 100)
                {
                    int n = Math.Min(100, list.Count - i);
                    for (int j = 0; j < n; j++) BinaryPrimitives.WriteUInt32LittleEndian(plain[(j * 4)..], list[i + j]);
                    Transmit(UdpWire.Nack, plain[..(n * 4)]);
                }
            }
            if (wantKey) Transmit(UdpWire.KeyRequest, []);
            if (now - lastHello >= 250)
            {
                lastHello = now;
                SendHello(now);
            }
            if (now - lastReport >= 5000)
            {
                long seconds = (now - lastReport) / 1000;
                lastReport = now;
                long packets = Interlocked.Exchange(ref _packets, 0), requests = Interlocked.Exchange(ref _requests, 0);
                long dropped = Interlocked.Exchange(ref _dropped, 0), recovered = Interlocked.Exchange(ref _recovered, 0);
                if (packets > 0)
                    _log($"UDP: {packets / seconds} pacotes/s, {requests} pedidos de reenvio, {recovered} recuperados, {dropped} quadros descartados.");
            }
        }
    }

    // Pacotes de um quadro que ficou incompleto: o último pode ter se perdido sem que nada depois denuncie o buraco.
    private void ExpandIncomplete(long now)
    {
        foreach (var (_, frame) in _frames)
        {
            if (frame.Complete || frame.BaseSeq < 0 || now - frame.First < 8) continue;
            for (int i = 0; i < frame.Count; i++)
            {
                if (frame.Got[i]) continue;
                uint seq = (uint)(frame.BaseSeq + i);
                if (!_missing.ContainsKey(seq) && ((int)(seq - _high) <= 0 || now - frame.First > 20))
                    _missing[seq] = new Miss { First = now };
            }
        }
    }

    private void SendHello(long now)
    {
        uint ack;
        lock (_ackSync) ack = _hasAck ? _ack : 0;
        Span<byte> plain = stackalloc byte[5];
        BinaryPrimitives.WriteUInt32LittleEndian(plain, ack);
        plain[4] = (byte)(now - Interlocked.Read(ref _lastHost) < 1500 && Interlocked.Read(ref _lastHost) != 0 ? 1 : 0);
        Transmit(UdpWire.Hello, plain);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _ready.CompleteAdding();
        _socket.Dispose();
        _cipher.Dispose();
        lock (_sync) Restart();
    }
}
