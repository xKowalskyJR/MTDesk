namespace MTDesk;

public sealed class Settings
{
    private const string FileName = "settings.json";

    public NetworkMode? Network { get; set; }
    public string CustomAddress { get; set; } = "";
    public bool StartWithWindows { get; set; }
    public bool PrivacyScreen { get; set; }
    public bool CloseToTray { get; set; } = true;
    public int Port { get; set; } = Protocol.DefaultPort;
    // Onde ficam os arquivos recebidos; vazio, a área de trabalho.
    public string ReceiveFolder { get; set; } = "";
    public bool English { get; set; }
    public bool LightTheme { get; set; }
    public string ProtectedPassword { get; set; } = "";

    public static Settings Load() => Storage.Load<Settings>(FileName);

    public void Save() => Storage.Save(FileName, this);
}
