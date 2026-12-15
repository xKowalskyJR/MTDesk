using System.Windows;

namespace MTDesk.Ui;

// Recebimento: arrastando um arquivo do outro PC e soltando fora da tela remota.
public partial class RemoteWindow
{
    // Usado pela thread de leitura e pela da janela.
    private readonly object _receiving = new();
    private FileReceiver? _receiver;
    private long _receiveTotal, _received, _shownAt;
    private int _receivedFiles, _failedFiles;

    // Onde salvar; sem valor, a área de trabalho.
    public string? ReceiveFolder { get; set; }

    private void InitializeReceiving()
    {
        Closed += (_, _) =>
        {
            lock (_receiving)
            {
                _receiver?.Dispose();
                _receiver = null;
            }
        };
    }

    private void ListenReceiving(Client.RemoteConnection connection)
    {
        connection.FileOffered += (total, count, name) => Dispatcher.BeginInvoke(() => AskToReceive(total, count, name));
        connection.FilePartReceived += OnFilePart;
    }

    private void RequestDragOut()
    {
        if (!_features.HasFlag(HostFeatures.SendsFiles)) return;
        var data = new byte[4];
        Put(data, 0, _last.X);
        Put(data, 2, _last.Y);
        _connection?.Send(Msg.DragOut, data);
    }

    private void AskToReceive(long total, int count, string name)
    {
        if (!IsLoaded || _receiver is not null) return;
        ReleaseAll();
        var file = name.Split('/')[0];
        string what = count == 1 ? $"\"{file}\" ({Size(total)})" : Loc.F("\"{0}\" e outros ({1} arquivos, {2})", file, count, Size(total));
        string where = string.IsNullOrWhiteSpace(ReceiveFolder)
            ? Loc.T("na área de trabalho deste computador")
            : Loc.F("em {0}", ReceiveFolder);
        bool accept = Dialog.Confirm(this, Loc.T("Receber arquivo?"),
            Loc.F("{0} do computador remoto. Salvar {1}?", what, where), Loc.T("Receber"), Loc.T("Recusar"));
        if (accept)
        {
            lock (_receiving)
            {
                _receiver = new FileReceiver(ReceiveFolder);
                (_receiveTotal, _received, _receivedFiles, _failedFiles) = (Math.Max(1, total), 0, 0, 0);
            }
            ShowTransfer(Loc.T("Recebendo..."), 0, "");
        }
        _connection?.Send(Msg.FileAccept, [(byte)(accept ? 1 : 0)]);
    }

    private void StopReceiving(string title)
    {
        lock (_receiving)
        {
            _receiver?.Dispose();
            _receiver = null;
        }
        _connection?.Send(Msg.FileAccept, [0]);
        ShowTransfer(title, 0, "");
        HideTransferLater();
    }

    // Sem recebimento aceito, tudo o que chegar é ignorado.
    private void OnFilePart(Msg type, byte[] payload)
    {
        lock (_receiving)
        {
            if (_receiver is null) return;
            switch (type)
            {
                case Msg.FileBatch: _receiver.NewBatch(); break;
                case Msg.FileStart: _receiver.Begin(payload); break;
                case Msg.FileCancel: _receiver.Cancel(); break;
                case Msg.FileChunk:
                    _receiver.Write(payload);
                    _received += payload.Length;
                    if (Environment.TickCount64 - _shownAt < 100) break;
                    _shownAt = Environment.TickCount64;
                    double percent = 100.0 * _received / _receiveTotal;
                    string detail = Loc.F("{0} de {1}", Size(_received), Size(_receiveTotal));
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (_receiver is not null) ShowTransfer(Loc.T("Recebendo..."), percent, detail);
                    });
                    break;
                case Msg.FileEnd:
                    var (saved, text) = _receiver.End();
                    if (saved) _receivedFiles++; else _failedFiles++;
                    _connection?.Send(Msg.FileResult, [(byte)(saved ? 1 : 0), .. System.Text.Encoding.UTF8.GetBytes(text)]);
                    break;
                case Msg.FileDone:
                    _receiver.Dispose();
                    _receiver = null;
                    int files = _receivedFiles, failed = _failedFiles;
                    Dispatcher.BeginInvoke(() =>
                    {
                        ShowTransfer(Loc.T(failed == 0 ? "Arquivo recebido" : "Recebimento com falhas"), 100,
                            files == 1 ? Loc.T("1 arquivo salvo na área de trabalho") : Loc.F("{0} arquivos salvos na área de trabalho", files));
                        HideTransferLater();
                    });
                    break;
            }
        }
    }
}
