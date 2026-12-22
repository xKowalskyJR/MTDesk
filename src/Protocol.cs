using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace MTDesk;

public enum Msg : byte
{
    Hello = 1,
    Auth = 2,
    AuthResult = 3,

    Frame = 10,
    Status = 11,
    Pong = 12,
    Screens = 13,
    Sound = 14,
    Privacy = 15,
    Features = 19,

    MouseMove = 20,
    MouseButton = 21,
    MouseWheel = 22,
    Key = 23,
    FrameAck = 24,
    Ping = 25,
    Options = 26,
    SetPrivacy = 27,
    ClipboardSync = 28,
    Clipboard = 29,

    FileBatch = 30,
    FileStart = 31,
    FileChunk = 32,
    FileEnd = 33,
    FileCancel = 34,
    FileResult = 35,
    DragOut = 36,
    FileOffer = 37,
    FileAccept = 38,
    FileDone = 39,
    MouseDelta = 40,
    MouseMode = 41,
    GameCursor = 42,
    CursorShape = 43,
    VideoFrame = 44,
    VideoMode = 45,
    KeyRequest = 46,
    UdpOffer = 47,
    Wallpaper = 48,
}

// Estado da tela preta, avisado a quem está controlando.
public enum PrivacyState : byte { Off = 0, Active = 1, Failed = 2, Unlocked = 3 }

// O que o computador controlado aceita. Quem controla só usa o que foi anunciado.
[Flags]
public enum HostFeatures : byte { None = 0, Extras = 1, PrivacyAllowed = 2, PrivacyInstalled = 4, SendsFiles = 8, Video = 16 }

public enum AuthStatus : byte { Ok = 0, WrongPassword = 1, Locked = 2, Busy = 3 }

// Cada mensagem: tipo (1 byte), tamanho (4 bytes), conteúdo. Tudo dentro de um canal TLS.
public static class Protocol
{
    public const int DefaultPort = 45820;
    public const int MinPasswordLength = 8;
    public const int MaxHandshakeMessage = 128;
    public const int MaxClipboard = 8 * 1024 * 1024;
    public const int FileChunkSize = 64 * 1024;
    public const int MaxInputMessage = MaxClipboard + 1;
    public const int MaxFrameMessage = 32 * 1024 * 1024;
    public const int SaltSize = 16;
    public const int NonceSize = 32;
    public const int MacSize = 32;

    public static readonly byte[] Magic = "MTD3"u8.ToArray();

    public static void Write(Stream stream, Msg type, ReadOnlySpan<byte> payload = default)
    {
        var buffer = new byte[5 + payload.Length];
        buffer[0] = (byte)type;
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(1), payload.Length);
        payload.CopyTo(buffer.AsSpan(5));
        stream.Write(buffer);
    }

    public static (Msg Type, byte[] Payload) Read(Stream stream, int maxLength)
    {
        Span<byte> header = stackalloc byte[5];
        stream.ReadExactly(header);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header[1..]);
        if (length < 0 || length > maxLength)
            throw new InvalidDataException("Mensagem com tamanho inválido.");
        var payload = new byte[length];
        stream.ReadExactly(payload);
        return ((Msg)header[0], payload);
    }

    public static byte[] DeriveKey(string password, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, 600_000, HashAlgorithmName.SHA256, 32);

    // O hash do certificado TLS entra na prova, o que impede um intermediário de repassar a autenticação.
    public static byte[] Proof(byte[] key, string role, byte[] certificateHash, byte[] first, byte[] second)
    {
        byte[] data = [.. Encoding.ASCII.GetBytes(role), .. certificateHash, .. first, .. second];
        return HMACSHA256.HashData(key, data);
    }
}
