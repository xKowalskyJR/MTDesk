using System.Diagnostics;
using System.Windows;
using MTDesk.Host;
using MTDesk.Ui;
using AdminMode = MTDesk.Host.AdminMode;

namespace MTDesk;

public partial class App : Application
{
    private EventWaitHandle? _show;
    private RegisteredWaitHandle? _wait;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        WindowTheme.Register();
        var saved = Settings.Load();
        Loc.Current.English = saved.English;
        Appearance.Apply(saved.LightTheme);
        WaitForPreviousVersion(e.Args);

        if (e.Args.Contains(AdminMode.InstallArgument))
        {
            try { AdminMode.Install(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
                or System.ComponentModel.Win32Exception)
            {
                Log.Write($"modo administrador: {error}");
                Dialog.Warn(null, Loc.T("Não foi possível ativar o modo administrador"), error.Message);
            }
            Shutdown();
            return;
        }
        if (AdminMode.TryOpenInstalled())
        {
            Shutdown();
            return;
        }
        AdminMode.UseProtectedData();

        bool first;
        try { _show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\MTDesk.Show", out first); }
        catch (UnauthorizedAccessException)
        {
            // Já há um MTDesk como administrador aberto.
            Shutdown();
            return;
        }
        if (!first)
        {
            _show.Set();
            Shutdown();
            return;
        }

        Updater.RemoveOldVersion();
        Log.Step("abrindo");
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Write(args.Exception.ToString());
            Dialog.Warn(null, Loc.T("Erro inesperado"), args.Exception.Message);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => Log.Write(args.ExceptionObject.ToString() ?? "erro");

        var window = new MainWindow(e.Args.Contains(Host.Startup.Argument));
        MainWindow = window;
        _wait = ThreadPool.RegisterWaitForSingleObject(_show, (_, _) => Dispatcher.BeginInvoke(window.BringUp),
            null, Timeout.Infinite, executeOnlyOnce: false);
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _wait?.Unregister(null);
        _show?.Dispose();
        base.OnExit(e);
    }

    private static void WaitForPreviousVersion(string[] args)
    {
        int index = Array.IndexOf(args, Updater.WaitArgument);
        if (index < 0 || index + 1 >= args.Length || !int.TryParse(args[index + 1], out int id)) return;
        try
        {
            using var previous = Process.GetProcessById(id);
            previous.WaitForExit(15_000);
        }
        catch (ArgumentException) { }
    }
}
