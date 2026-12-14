using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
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

    public DeviceStatus Status
    {
        get => _status;
        set { _status = value; Refresh(); }
    }

    public string StatusText => _status switch
    {
        DeviceStatus.Online => "Online",
        DeviceStatus.Offline => "Offline",
        _ => "Verificando...",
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
    private const string DeviceHint = "Clique duas vezes em um computador para conectar.";

    private readonly ObservableCollection<DeviceRow> _rows = new();
    private readonly DispatcherTimer _deviceTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private bool _connecting;
    private int _remoteWindows;
    private bool _closed;

    private DeviceRow? SelectedRow => DeviceList.SelectedItem as DeviceRow;

    private void InitializeDevices()
    {
        foreach (var device in Storage.Load<List<Device>>(Device.FileName)) _rows.Add(new DeviceRow(device));
        DeviceList.ItemsSource = _rows;
        UpdateEmptyText();

        AddButton.Click += (_, _) => AddDevice();
        EditButton.Click += (_, _) => EditDevice();
        RemoveButton.Click += (_, _) => RemoveDevice();
        ConnectButton.Click += async (_, _) => await ConnectAsync();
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
        _deviceTimer.Tick += (_, _) => CheckDevices();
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
        var status = await Task.Run(() => DeviceProbe.CheckAsync(address, Protocol.DefaultPort));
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
        dialog.CopyTo(row.Device);
        row.Status = DeviceStatus.Checking;
        SaveDevices();
        CheckDevice(row);
    }

    private void RemoveDevice()
    {
        if (SelectedRow is not { } row) return;
        if (!Dialog.Confirm(this, "Remover computador?", $"\"{row.Name}\" será removido da lista.", "Remover", "Cancelar")) return;
        _rows.Remove(row);
        SaveDevices();
    }

    private void SaveDevices()
    {
        UpdateEmptyText();
        try { Storage.Save(Device.FileName, _rows.Select(r => r.Device).ToList()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Warn($"Não foi possível salvar a lista: {e.Message}");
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

    private async Task ConnectAsync()
    {
        if (_connecting || SelectedRow is not { } row) return;
        var password = Storage.Unprotect(row.Device.ProtectedPassword);
        if (password.Length == 0)
        {
            Warn("Não foi possível ler a senha salva. Edite o computador e informe a senha novamente.");
            return;
        }

        _connecting = true;
        ConnectButton.IsEnabled = false;
        Hint.Text = $"Conectando em {row.Name}...";
        try
        {
            var connection = await RemoteConnection.ConnectAsync(row.Device.Address, Protocol.DefaultPort, password);
            OpenRemote(new RemoteWindow(connection, row.Name));
        }
        catch (Exception e) when (e is IOException or SocketException or InvalidDataException or ArgumentException)
        {
            Warn(e.Message);
        }
        finally
        {
            _connecting = false;
            ConnectButton.IsEnabled = true;
            Hint.Text = DeviceHint;
        }
    }
}
