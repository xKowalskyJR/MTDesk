using System.Buffers.Binary;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace MTDesk;

// Canal UDP do vídeo H.264. A chave vem pelo canal TLS; cada datagrama é cifrado e autenticado.
// Formato: tipo (1 byte), contador (8 bytes), conteúdo cifrado, marca de autenticação (16 bytes).
public static class UdpWire
{
    public const byte Data = 1, Beacon = 6, Hello = 2, Ack = 3, Nack = 4, KeyRequest = 5, MouseMove = 7, MouseDelta = 8;
    public const int Chunk = 1100;
    public const int DataHeader = 9;
    public const int KeySize = 32;

    public static bool FromHost(byte type) => type is Data or Beacon;

    // Sem isto o Windows derruba o socket quando o outro lado fecha a porta.
    public static void IgnoreResets(Socket socket)
    {
        try { socket.IOControl(-1744830452, [0, 0, 0, 0], null); }
        catch (Exception e) when (e is SocketException or PlatformNotSupportedException) { }
    }
}

public sealed class UdpCipher : IDisposable
{
    private const int Header = 9, Tag = 16;

    private readonly AesGcm _aes;
    private readonly object _sync = new();

    public UdpCipher(byte[] key) => _aes = new AesGcm(key, Tag);

    public byte[] Seal(byte type, long counter, ReadOnlySpan<byte> plain)
    {
        var packet = new byte[Header + plain.Length + Tag];
        packet[0] = type;
        BinaryPrimitives.WriteInt64LittleEndian(packet.AsSpan(1), counter);
        Span<byte> nonce = stackalloc byte[12];
        Nonce(type, counter, nonce);
        lock (_sync)
            _aes.Encrypt(nonce, plain, packet.AsSpan(Header, plain.Length), packet.AsSpan(Header + plain.Length, Tag), packet.AsSpan(0, Header));
        return packet;
    }

    // Devolve o tamanho do conteúdo, ou -1 se o datagrama não for autêntico.
    public int Open(ReadOnlySpan<byte> packet, out byte type, out long counter, Span<byte> plain)
    {
        type = 0;
        counter = 0;
        if (packet.Length < Header + Tag) return -1;
        int length = packet.Length - Header - Tag;
        if (length > plain.Length) return -1;
        type = packet[0];
        counter = BinaryPrimitives.ReadInt64LittleEndian(packet[1..]);
        Span<byte> nonce = stackalloc byte[12];
        Nonce(type, counter, nonce);
        try
        {
            lock (_sync)
                _aes.Decrypt(nonce, packet.Slice(Header, length), packet.Slice(Header + length, Tag), plain[..length], packet[..Header]);
        }
        catch (CryptographicException) { return -1; }
        return length;
    }

    private static void Nonce(byte type, long counter, Span<byte> nonce)
    {
        nonce[0] = (byte)(UdpWire.FromHost(type) ? 0 : 1);
        BinaryPrimitives.WriteInt64LittleEndian(nonce[4..], counter);
    }

    public void Dispose() => _aes.Dispose();
}
