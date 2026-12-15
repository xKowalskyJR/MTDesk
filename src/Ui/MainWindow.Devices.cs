using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MTDesk.Client;

namespace MTDesk.Ui;

public sealed class DeviceRow(Device device) : INotifyPropertyChanged
{
    private DeviceStatus _status = DeviceStatus.Checking;

    public event PropertyChangedEventHandler? PropertyChanged;

    public Device Device { get; } = device;
    public string Name => Device.Name;
    public string Address => Device.Address;
    public bool Checking { get; set; }
    public ImageSource? Preview { get; private set; } = Previews.Load(device.Address);

    public void ReloadPreview()
    {
        Preview = Previews.Load(Device.Address);
        Refresh();
    }

    public DeviceStatus Status
    {
        get => _status;
        set { _status = value; Refresh(); }
    }

    public string StatusText => _status switch
    {
        DeviceStatus.Online => "Online",
        DeviceStatus.Offline => "Offline",
        _ => Loc.T("Verificando..."),
    };

    public Brush Color => _status switch
    {
        DeviceStatus.Online => Brushes.LimeGreen,
        DeviceStatus.Offline => Brushes.IndianRed,
        _ => Brushes.Gray,
    };

    public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}

public partial class MainWindow
{
    private static readonly TimeSpan ReconnectLimit = TimeSpan.FromSeconds(30);
    private const string DeviceHint = "Clique na imagem de um computador para conectar.";

    private readonly ObservableCollection<DeviceRow> _rows = new();
    private readonly DispatcherTimer _deviceTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private bool _connecting;
    private int _remoteWindows;
    private bool _closed;
    private CancellationTokenSource? _reconnect;

    private DeviceRow? SelectedRow => DeviceList.SelectedItem as DeviceRow;

    private void InitializeDevices()
    {
        foreach (var device in Storage.Load<List<Device>>(Device.FileName)) _rows.Add(new DeviceRow(device));
        DeviceList.ItemsSource = _rows;
        UpdateEmptyText();

        Hint.Text = Loc.T(DeviceHint);
        AddButton.Click += (_, _) => AddDevice();
        DeviceList.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnCardButton));
        DeviceList.MouseDoubleClick += async (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source &&
                ItemsControl.ContainerFromElement(DeviceList, source) is ListBoxItem)
                await ConnectAsync();
        };
        DeviceList.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter) await ConnectAsync();
            else if (e.Key == Key.Delete) RemoveDevice();
        };
        _deviceTimer.Tick += (_, _) =>
        {
            if (IsVisible && WindowState != WindowState.Minimized) CheckDevices();
        };
    }

    // Os botões de dentro do cartão: conectar, transferir arquivos e o menu.
    private async void OnCardButton(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not Button { Tag: string action, DataContext: DeviceRow row } button) return;
        DeviceList.SelectedItem = row;
        if (action == "connect") await ConnectAsync();
        else if (action == "files") await ConnectAsync(sendFiles: true);
        else if (action == "menu") ShowDeviceMenu(button);
    }

    private void ShowDeviceMenu(Button button)
    {
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        void Add(string glyph, string text, Action action)
        {
            var item = new MenuItem
            {
                Header = text,
                Icon = new TextBlock { Style = (Style)FindResource("Glyph"), Text = glyph },
            };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Add("\uE70F", Loc.T("Editar"), EditDevice);
        Add("\uE74D", Loc.T("Remover"), RemoveDevice);
        menu.IsOpen = true;
    }

    private void StartDevices()
    {
        CheckDevices();
        _deviceTimer.Start();
    }

    private void StopDevices() => _deviceTimer.Stop();

    private void CheckDevices()
    {
        foreach (var row in _rows) CheckDevice(row);
    }

    private async void CheckDevice(DeviceRow row)
    {
        if (row.Checking) return;
        row.Checking = true;
        var address = row.Device.Address;
        int port = row.Device.Port;
        var status = await Task.Run(() => DeviceProbe.CheckAsync(address, port));
        row.Checking = false;
        if (row.Device.Address == address) row.Status = status;
    }

    private void AddDevice()
    {
        var dialog = new DeviceWindow { Owner = this };
        if (dialog.ShowDialog() != true) return;
        var device = new Device();
        dialog.CopyTo(device);
        var row = new DeviceRow(device);
        _rows.Add(row);
        SaveDevices();
        CheckDevice(row);
    }

    private void EditDevice()
    {
        if (SelectedRow is not { } row) return;
        var dialog = new DeviceWindow(row.Device) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        var before = row.Address;
        dialog.CopyTo(row.Device);
        if (before != row.Address) Previews.Delete(before);
        row.ReloadPreview();
        row.Status = DeviceStatus.Checking;
        SaveDevices();
        CheckDevice(row);
    }

    private void RemoveDevice()
    {
        if (SelectedRow is not { } row) return;
        if (!Dialog.Confirm(this, Loc.T("Remover computador?"), Loc.F("\"{0}\" será removido da lista.", row.Name), Loc.T("Remover"), Loc.T("Cancelar"))) return;
        _rows.Remove(row);
        Previews.Delete(row.Address);
        SaveDevices();
    }

    private void SaveDevices()
    {
        UpdateEmptyText();
        try { Storage.Save(Device.FileName, _rows.Select(r => r.Device).ToList()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Warn(Loc.F("Não foi possível salvar a lista: {0}", e.Message));
        }
    }

    private void UpdateEmptyText() =>
        EmptyText.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    // Durante o acesso o menu sai da frente; volta quando a última tela remota é fechada.
    private void OpenRemote(RemoteWindow remote)
    {
        _remoteWindows++;
        remote.Closed += (_, _) =>
        {
            if (--_remoteWindows == 0 && !_closed) BringUp();
        };
        remote.Show();
        Hide();
    }

    // A conexão caiu (rede, reinício do outro PC, atualização): tenta voltar sozinho até o computador responder.
    private async Task ReconnectAsync(DeviceRow row, string password)
    {
        _reconnect?.Cancel();
        var cancel = _reconnect = new CancellationTokenSource();
        Hint.Text = Loc.F("Conexão perdida com {0}. Tentando reconectar...", row.Name);
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        while (elapsed.Elapsed < ReconnectLimit && !cancel.IsCancellationRequested && !_closed)
        {
            try { await Task.Delay(3000, cancel.Token); }
            catch (OperationCanceledException) { return; }
            if (_connecting || !_rows.Contains(row)) return;
            RemoteConnection connection;
            try { connection = await RemoteConnection.ConnectAsync(row.Device.Address, row.Device.Port, password); }
            catch (ConnectionRefusedException e) when (e.Status != AuthStatus.Busy)
            {
                Hint.Text = Loc.T(DeviceHint);
                Warn(e.Message);
                return;
            }
            catch (Exception e) when (e is IOException or SocketException or InvalidDataException or ArgumentException) { continue; }
            if (cancel.IsCancellationRequested || _closed) { connection.Dispose(); return; }
            Hint.Text = Loc.T(DeviceHint);
            await ConnectAsync(row, false, connection);
            return;
        }
        if (!cancel.IsCancellationRequested) Hint.Text = Loc.T(DeviceHint);
    }

    private async Task ConnectAsync(bool sendFiles = false)
    {
        if (_connecting || SelectedRow is not { } row) return;
        await ConnectAsync(row, sendFiles);
    }

    private async Task ConnectAsync(DeviceRow row, bool sendFiles = false, RemoteConnection? ready = null)
    {
        _reconnect?.Cancel();
        var password = Storage.Unprotect(row.Device.ProtectedPassword);
        if (password.Length == 0)
        {
            Warn(Loc.T("Não foi possível ler a senha salva. Edite o computador e informe a senha novamente."));
            return;
        }

        // A tela remota abre já, com "Conectando...", e fecha sozinha se a conexão falhar.
        _connecting = true;
        var pending = ready is null ? RemoteConnection.ConnectAsync(row.Device.Address, row.Device.Port, password) : Task.FromResult(ready);
        var remote = new RemoteWindow(pending, row.Name)
        {
            PreviewKey = row.Address,
            SendWhenReady = sendFiles,
            ReceiveFolder = _settings.ReceiveFolder,
        };
        remote.ConnectionFailed += message =>
        {
            remote.Close();
            Warn(message);
        };
        remote.ConnectionLost += reason => Dispatcher.BeginInvoke(async () => await ReconnectAsync(row, password));
        remote.Closed += (_, _) => row.ReloadPreview();
        OpenRemote(remote);
        try { await pending; }
        catch (Exception e) when (e is IOException or SocketException or InvalidDataException or ArgumentException) { }
        finally { _connecting = false; }
    }
}
