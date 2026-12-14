using System.Diagnostics;
using MTDesk.Host;

namespace MTDesk;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        WaitForPreviousVersion(args);

        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\MTDesk.Show", out bool first);
        if (!first)
        {
            show.Set();
            return;
        }
        Updater.RemoveOldVersion();

        var form = new MainForm(args.Contains(Startup.Argument));
        RegisteredWaitHandle? wait = null;
        form.HandleCreated += (_, _) => wait ??= ThreadPool.RegisterWaitForSingleObject(show, (_, _) =>
        {
            if (form.IsHandleCreated && !form.IsDisposed) form.BeginInvoke(form.BringUp);
        }, null, Timeout.Infinite, executeOnlyOnce: false);

        Application.Run(form);
        wait?.Unregister(null);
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
