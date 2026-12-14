using System.Windows.Threading;

namespace MTDesk;

public static class Log
{
    private const long MaxSize = 200 * 1024;
    private static readonly object Sync = new();
    private static volatile string _step = "início";

    public static void Step(string step)
    {
        _step = step;
        Write(step);
    }

    public static void Write(string message)
    {
        try
        {
            lock (Sync)
            {
                Directory.CreateDirectory(Storage.Folder);
                var path = Path.Combine(Storage.Folder, "log.txt");
                if (File.Exists(path) && new FileInfo(path).Length > MaxSize) File.Delete(path);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{Updater.CurrentVersion}] {message}{Environment.NewLine}");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    // Registra quando a janela passa mais de 5 segundos sem responder.
    public static void WatchWindow(Dispatcher dispatcher)
    {
        // Precisa ser chamado na própria thread da janela.
        uint windowThread = HangReport.GetCurrentThreadId();
        new Thread(() =>
        {
            while (!dispatcher.HasShutdownStarted)
            {
                Thread.Sleep(2000);
                var answer = dispatcher.BeginInvoke(DispatcherPriority.Input, () => { });
                if (answer.Wait(TimeSpan.FromSeconds(5)) != DispatcherOperationStatus.Pending) continue;
                Write($"Janela sem responder. Última etapa: {_step}");
                try { Write(HangReport.Describe(windowThread)); }
                catch (Exception e) { Write($"Não foi possível diagnosticar: {e.Message}"); }
                var urgent = dispatcher.BeginInvoke(DispatcherPriority.Send, () => { });
                bool ran = urgent.Wait(TimeSpan.FromSeconds(2)) == DispatcherOperationStatus.Completed;
                Write($"Tarefa de prioridade alta: {(ran ? "atendida" : "não atendida")}");
                answer.Wait();
                Write("Janela voltou a responder.");
            }
        })
        { IsBackground = true, Name = "watchdog" }.Start();
    }
}
