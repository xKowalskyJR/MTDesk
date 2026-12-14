namespace MTDesk;

public sealed class Settings
{
    private const string FileName = "settings.json";

    public NetworkMode? Network { get; set; }
    public string CustomAddress { get; set; } = "";
    public bool StartWithWindows { get; set; }
    public int Port { get; set; } = Protocol.DefaultPort;
    public string ProtectedPassword { get; set; } = "";

    public static Settings Load() => Storage.Load<Settings>(FileName);

    public void Save() => Storage.Save(FileName, this);
}
