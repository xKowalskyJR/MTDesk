namespace MTDesk;

// O que quem controla escolhe na barra da tela remota.
public sealed record StreamOptions(byte Quality, byte Fps, byte Scale, byte Screen, bool RemoteCursor, bool Audio)
{
    public const byte PrimaryScreen = 255;
    public const int Size = 6;

    // Qualidade 0 é o modo automático: o outro computador começa no teto e baixa conforme a demora da rede.
    public const byte Automatic = 0, AutomaticCeiling = 85;

    // Sem limite: o vídeo sai na velocidade que o computador e a rede aguentarem.
    public const byte UnlimitedFps = 255;

    public static readonly StreamOptions Default = new(65, 60, 100, PrimaryScreen, false, false);

    public byte[] ToBytes() => [Quality == Automatic ? AutomaticCeiling : Quality, Fps, Scale, Screen, (byte)(RemoteCursor ? 1 : 0), (byte)(Audio ? 1 : 0)];

    public static StreamOptions Parse(ReadOnlySpan<byte> data) => new(
        Math.Clamp(data[0], (byte)10, (byte)95),
        Math.Clamp(data[1], (byte)5, (byte)60),
        Math.Clamp(data[2], (byte)25, (byte)100),
        data[3],
        data[4] != 0,
        data[5] != 0);
}
