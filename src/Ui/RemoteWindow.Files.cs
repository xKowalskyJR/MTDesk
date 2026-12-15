using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using MTDesk.Client;

namespace MTDesk.Ui;

// Envio de arquivos: arrastando para a janela ou pelo botão da barra.
public partial class RemoteWindow
{
    private FileSender? _sender;
    private CancellationTokenSource? _sending;
    private readonly Queue<string[]> _waiting = new();
    private DispatcherTimer? _bannerTimer;
    private bool _bannerShown;
    private long _sentBytes;
    private string _sendingName = "";
    private string? _openPath;

    private void InitializeFiles()
    {
        InitializeReceiving();
        FilesButton.Click += (_, _) => PickFiles();
        ShotButton.Click += (_, _) => SaveScreenshot();
        OpenFolderButton.Click += (_, _) =>
        {
            if (_openPath is null) return;
            try { System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{_openPath}\""); }
            catch (System.ComponentModel.Win32Exception) { }
        };
        CancelTransfer.Click += (_, _) =>
        {
            if (_receiver is not null) StopReceiving(Loc.T("Recebimento cancelado"));
            else if (_sending is null) Transfer.Visibility = Visibility.Collapsed;
            _waiting.Clear();
            _sending?.Cancel();
        };
    }

    // Vindo do botão "Transferir arquivos" do cartão: abre a escolha assim que der.
    public bool SendWhenReady { get; set; }

    private void PickFiles()
    {
        var dialog = new OpenFileDialog { Multiselect = true, Title = Loc.T("Enviar para o computador remoto") };
        if (dialog.ShowDialog(this) == true) SendFiles(dialog.FileNames);
    }

    // A imagem inteira da tela remota, como está agora, em Imagens\MTDesk.
    private void SaveScreenshot()
    {
        var frame = CurrentFrame();
        if (frame is null) return;
        try
        {
            var folder = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "MTDesk");
            Directory.CreateDirectory(folder);
            var path = System.IO.Path.Combine(folder, $"{DateTime.Now:yyyy-MM-dd HH.mm.ss}.png");
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(frame));
            using (var file = File.Create(path)) encoder.Save(file);
            ShowTransfer(Loc.T("Captura salva"), 100, path);
            _openPath = path;
            OpenFolderButton.Visibility = Visibility.Visible;
            HideTransferLater(10000);
            return;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            ShowTransfer(Loc.F("Não foi possível salvar a captura: {0}", e.Message), 0, "");
        }
        HideTransferLater();
    }

    private void ReadDrop(IntPtr drop)
    {
        var paths = FileDrop.Read(drop);
        Dispatcher.BeginInvoke(() => SendFiles(paths));
    }

    private async void SendFiles(string[] paths)
    {
        if (paths.Length == 0 || _sender is null) return;
        if (!_features.HasFlag(HostFeatures.Extras))
        {
            Dialog.Info(this, Loc.T("Atualização necessária"), Loc.T("Atualize o MTDesk no computador remoto para enviar arquivos."));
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
                ShowTransfer(Loc.T("Preparando o envio..."), 0, "");
                var next = _waiting.Dequeue();
                var items = await Task.Run(() => FileSender.Collect(next), cancel.Token);
                if (items.Count == 0) continue;

                long total = Math.Max(1, items.Sum(i => i.Size));
                string title = items.Count == 1 ? Loc.T("Enviando 1 arquivo") : Loc.F("Enviando {0} arquivos", items.Count);
                _sentBytes = 0;
                _sendingName = items[0].Name;
                void Refresh(object? sender, EventArgs e) =>
                    ShowTransfer(title, 100.0 * Interlocked.Read(ref _sentBytes) / total,
                        Loc.F("{0} de {1}", Size(Interlocked.Read(ref _sentBytes)), Size(total)) + $"  ·  {_sendingName}");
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
            ShowTransfer(Loc.T(errors.Count == 0 ? "Envio concluído" : "Envio com falhas"), 100,
                count == 1 ? Loc.T("1 arquivo salvo na área de trabalho remota")
                    : Loc.F("{0} arquivos salvos na área de trabalho remota", count));
            if (errors.Count > 0 && IsLoaded)
                Dialog.Warn(this, Loc.T("Alguns arquivos não foram enviados"), string.Join("\n", errors.Take(5)));
        }
        catch (OperationCanceledException)
        {
            ShowTransfer(Loc.T("Envio cancelado"), 0, "");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or AggregateException or ArgumentException)
        {
            ShowTransfer(Loc.T("Envio interrompido"), 0, e.Message);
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
        OpenFolderButton.Visibility = Visibility.Collapsed;
        TransferTitle.Text = title;
        TransferBar.Value = percent;
        TransferText.Text = detail;
    }

    private async void HideTransferLater(int milliseconds = 5000)
    {
        var shown = TransferText.Text;
        await Task.Delay(milliseconds);
        // Se outra mensagem tomou o lugar, ela cuida do próprio tempo.
        if (_sending is null && _receiver is null && TransferText.Text == shown) Transfer.Visibility = Visibility.Collapsed;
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
}
