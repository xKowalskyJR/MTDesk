using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using MTDesk.Host;
using MTDesk.Ui;

namespace MTDesk;

public partial class App : Application
{
    private EventWaitHandle? _show;
    private RegisteredWaitHandle? _wait;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        WaitForPreviousVersion(e.Args);

        _show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\MTDesk.Show", out bool first);
        if (!first)
        {
            _show.Set();
            Shutdown();
            return;
        }

        // Desenhar pela CPU mantém o driver de vídeo, e as DLLs que vêm junto com ele, fora do programa.
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;

        Updater.RemoveOldVersion();
        Log.Step("abrindo");
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Write(args.Exception.ToString());
            MessageBox.Show(args.Exception.Message, "MTDesk", MessageBoxButton.OK, MessageBoxImage.Error);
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
