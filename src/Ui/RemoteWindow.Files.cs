using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using MTDesk.Client;

namespace MTDesk.Ui;

// Envio de arquivos: arrastando para a janela ou pelo botão da barra.
public partial class RemoteWindow
{
    private const int WM_DROPFILES = 0x233, WM_COPYDATA = 0x4A, WM_COPYGLOBALDATA = 0x49;

    private FileSender? _sender;
    private CancellationTokenSource? _sending;
    private readonly Queue<string[]> _waiting = new();
    private DispatcherTimer? _bannerTimer;
    private bool _bannerShown;
    private long _sentBytes;
    private string _sendingName = "";

    private void InitializeFiles()
    {
        _sender = new FileSender(_connection);
        FilesButton.Click += (_, _) =>
        {
            var dialog = new OpenFileDialog { Multiselect = true, Title = "Enviar para o computador remoto" };
            if (dialog.ShowDialog(this) == true) SendFiles(dialog.FileNames);
        };
        CancelTransfer.Click += (_, _) =>
        {
            if (_sending is null) Transfer.Visibility = Visibility.Collapsed;
            _waiting.Clear();
            _sending?.Cancel();
        };
    }

    // O arrastar e soltar clássico funciona mesmo com o MTDesk como administrador; o do WPF não.
    private void AcceptDrops(IntPtr window)
    {
        RevokeDragDrop(window);
        DragAcceptFiles(window, true);
        foreach (int message in new[] { WM_DROPFILES, WM_COPYDATA, WM_COPYGLOBALDATA })
            ChangeWindowMessageFilterEx(window, message, 1, IntPtr.Zero);
    }

    private void ReadDrop(IntPtr drop)
    {
        var paths = new string[DragQueryFile(drop, uint.MaxValue, null, 0)];
        for (uint i = 0; i < paths.Length; i++)
        {
            var name = new StringBuilder((int)DragQueryFile(drop, i, null, 0) + 1);
            DragQueryFile(drop, i, name, name.Capacity);
            paths[i] = name.ToString();
        }
        DragFinish(drop);
        Dispatcher.BeginInvoke(() => SendFiles(paths));
    }

    private async void SendFiles(string[] paths)
    {
        if (paths.Length == 0) return;
        if (!_features.HasFlag(HostFeatures.Extras))
        {
            Dialog.Info(this, "Atualização necessária", "Atualize o MTDesk no computador remoto para enviar arquivos.");
            return;
        }
        _waiting.Enqueue(paths);
        if (_sending is not null) return;

        using var cancel = _sending = new CancellationTokenSource();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        var errors = new List<string>();
        int count = 0;
        try
        {
            while (_waiting.Count > 0)
            {
                ShowTransfer("Preparando o envio...", 0, "");
                var next = _waiting.Dequeue();
                var items = await Task.Run(() => FileSender.Collect(next), cancel.Token);
                if (items.Count == 0) continue;

                long total = Math.Max(1, items.Sum(i => i.Size));
                string title = items.Count == 1 ? "Enviando 1 arquivo" : $"Enviando {items.Count} arquivos";
                _sentBytes = 0;
                _sendingName = items[0].Name;
                void Refresh(object? sender, EventArgs e) =>
                    ShowTransfer(title, 100.0 * Interlocked.Read(ref _sentBytes) / total,
                        $"{Size(Interlocked.Read(ref _sentBytes))} de {Size(total)}  ·  {_sendingName}");
                timer.Tick += Refresh;
                timer.Start();
                var failed = await Task.Run(() => _sender!.Send(items, (sent, name) =>
                {
                    Interlocked.Exchange(ref _sentBytes, sent);
                    _sendingName = name;
                }, cancel.Token), cancel.Token);
                timer.Stop();
                timer.Tick -= Refresh;
                errors.AddRange(failed);
                count += items.Count - failed.Count;
            }
            ShowTransfer(errors.Count == 0 ? "Envio concluído" : "Envio com falhas", 100,
                count == 1 ? "1 arquivo salvo na área de trabalho remota"
                    : $"{count} arquivos salvos na área de trabalho remota");
            if (errors.Count > 0 && IsLoaded)
                Dialog.Warn(this, "Alguns arquivos não foram enviados", string.Join("\n", errors.Take(5)));
        }
        catch (OperationCanceledException)
        {
            ShowTransfer("Envio cancelado", 0, "");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or AggregateException or ArgumentException)
        {
            ShowTransfer("Envio interrompido", 0, e.Message);
        }
        finally
        {
            timer.Stop();
            _sending = null;
            _waiting.Clear();
            HideTransferLater();
        }
    }

    private void ShowTransfer(string title, double percent, string detail)
    {
        Transfer.Visibility = Visibility.Visible;
        TransferTitle.Text = title;
        TransferBar.Value = percent;
        TransferText.Text = detail;
    }

    private async void HideTransferLater()
    {
        await Task.Delay(5000);
        if (_sending is null) Transfer.Visibility = Visibility.Collapsed;
    }

    private void ShowBanner(string? text)
    {
        if (text is null) return;
        _bannerShown = true;
        BannerText.Text = text;
        Banner.Visibility = Visibility.Visible;
        _bannerTimer?.Stop();
        _bannerTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _bannerTimer.Tick += (_, _) =>
        {
            _bannerTimer.Stop();
            Banner.Visibility = Visibility.Collapsed;
        };
        _bannerTimer.Start();
    }

    private static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):F1} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):F1} MB",
        _ => $"{Math.Max(1, bytes >> 10)} KB",
    };

    [DllImport("ole32.dll")] private static extern int RevokeDragDrop(IntPtr window);
    [DllImport("shell32.dll")] private static extern void DragAcceptFiles(IntPtr window, bool accept);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "DragQueryFileW")]
    private static extern uint DragQueryFile(IntPtr drop, uint index, StringBuilder? name, int length);
    [DllImport("shell32.dll")] private static extern void DragFinish(IntPtr drop);
    [DllImport("user32.dll")] private static extern bool ChangeWindowMessageFilterEx(IntPtr window, int message, int action, IntPtr info);
}
