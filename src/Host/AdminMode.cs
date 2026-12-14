using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace MTDesk.Host;

// Modo administrador: necessário para mexer no Gerenciador de Tarefas e em outros programas elevados.
// O MTDesk passa a morar em "Arquivos de Programas", com os dados dentro, onde só administrador grava.
// Assim um programa comum não consegue trocar o executável nem a senha e pegar carona no privilégio.
// Uma tarefa agendada abre o programa já elevado, sem pedir confirmação a cada vez.
public static class AdminMode
{
    public const string InstallArgument = "--instalar-admin";
    private const string OpenTask = "MTDesk";
    private const string LogonTask = "MTDesk ao entrar";
    private const string SourceFile = "origem.txt";
    private static readonly string[] DataFiles = ["settings.json", "devices.json", "viewer.json"];

    public static string Folder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "MTDesk");

    public static string Executable { get; } = Path.Combine(Folder, "MTDesk.exe");
    private static string DataFolder => Path.Combine(Folder, "dados");

    // Este processo é o instalado e está elevado.
    public static bool Active => Environment.IsPrivilegedProcess &&
        string.Equals(Environment.ProcessPath, Executable, StringComparison.OrdinalIgnoreCase);

    public static void UseProtectedData()
    {
        if (Active) Storage.Folder = DataFolder;
    }

    // Aberto sem privilégio com o modo ligado: passa a vez para a tarefa, que abre o instalado.
    public static bool TryOpenInstalled() =>
        !Environment.IsPrivilegedProcess && File.Exists(Executable) && Tasks($"/Run /TN \"{OpenTask}\"") == 0;

    // Pede ao Windows para abrir este executável como administrador e fazer a instalação.
    public static bool RequestInstall()
    {
        try
        {
            var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
            info.ArgumentList.Add(InstallArgument);
            info.ArgumentList.Add(Updater.WaitArgument);
            info.ArgumentList.Add(Environment.ProcessId.ToString());
            Process.Start(info);
            return true;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false; // a pessoa recusou a confirmação
        }
    }

    // Roda já elevado.
    public static void Install()
    {
        string source = Environment.ProcessPath!;
        Directory.CreateDirectory(DataFolder);
        if (!string.Equals(source, Executable, StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(source, Executable, overwrite: true);
            File.WriteAllText(Path.Combine(Folder, SourceFile), source);
            CopyData(Storage.Folder, DataFolder);
        }

        Register(OpenTask, logon: false);
        var settings = Path.Combine(DataFolder, "settings.json");
        SetStartup(File.Exists(settings) && File.ReadAllText(settings).Contains("\"StartWithWindows\": true"));
        Start(Executable);
    }

    // Volta ao modo comum. Roda no processo elevado. Devolve de onde o programa foi instalado.
    public static string Uninstall()
    {
        PrivacyScreen.Remove();
        Tasks($"/Delete /F /TN \"{LogonTask}\"");
        Tasks($"/Delete /F /TN \"{OpenTask}\"");
        var user = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MTDesk");
        CopyData(DataFolder, user);

        var sourceFile = Path.Combine(Folder, SourceFile);
        var source = File.Exists(sourceFile) ? File.ReadAllText(sourceFile) : "";
        return source;
    }

    // Iniciar com o Windows, quando o modo administrador está ligado.
    public static void SetStartup(bool enabled)
    {
        if (enabled) Register(LogonTask, logon: true);
        else Tasks($"/Delete /F /TN \"{LogonTask}\"");
    }

    private static void CopyData(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var name in DataFiles)
            if (File.Exists(Path.Combine(from, name)))
                File.Copy(Path.Combine(from, name), Path.Combine(to, name), overwrite: true);
    }

    private static void Start(string executable)
    {
        var info = new ProcessStartInfo(executable) { UseShellExecute = false };
        info.ArgumentList.Add(Updater.WaitArgument);
        info.ArgumentList.Add(Environment.ProcessId.ToString());
        Process.Start(info);
    }

    private static void Register(string name, bool logon)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var file = Path.Combine(Folder, "tarefa.xml");
        File.WriteAllText(file, TaskXml(identity.User!.Value, Executable, logon), Encoding.Unicode);
        int result = Tasks($"/Create /F /TN \"{name}\" /XML \"{file}\"");
        File.Delete(file);
        if (result != 0) throw new InvalidOperationException(Loc.T("O Windows não criou a tarefa de inicialização."));
    }

    public static string TaskXml(string user, string executable, bool logon)
    {
        string trigger = logon ? $"<LogonTrigger><UserId>{user}</UserId></LogonTrigger>" : "";
        string arguments = logon ? $"<Arguments>{Startup.Argument}</Arguments>" : "";
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <Triggers>{trigger}</Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{user}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>Parallel</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>5</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{SecurityElement.Escape(executable)}</Command>
                  {arguments}
                </Exec>
              </Actions>
            </Task>
            """;
    }

    private static int Tasks(string arguments)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var process = Process.Start(info)!;
        process.WaitForExit(15_000);
        return process.HasExited ? process.ExitCode : -1;
    }
}
