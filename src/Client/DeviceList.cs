using System.Net.Sockets;

namespace MTDesk.Client;

public sealed class DeviceList : UserControl
{
    private readonly List<Device> _devices = Storage.Load<List<Device>>(Device.FileName);
    private readonly ListView _list = new()
    {
        Dock = DockStyle.Fill,
        View = View.Details,
        FullRowSelect = true,
        MultiSelect = false,
        HideSelection = false,
    };
    private readonly Label _hint = new() { Dock = DockStyle.Bottom, AutoSize = false, Height = 24, TextAlign = ContentAlignment.MiddleLeft };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 5000 };
    private readonly HashSet<Device> _checking = new();
    private bool _connecting;

    private const string Hint = "Dê dois cliques em um PC para conectar.";

    public DeviceList()
    {
        _list.Columns.Add("Nome", 140);
        _list.Columns.Add("IP", 120);
        _list.Columns.Add("Status", 140);
        _list.ItemActivate += async (_, _) => await ConnectAsync();
        _list.KeyDown += (_, e) => { if (e.KeyCode == Keys.Delete) Remove(); };

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        buttons.Controls.AddRange([
            MakeButton("Adicionar", Add),
            MakeButton("Editar", Edit),
            MakeButton("Remover", Remove),
            MakeButton("Conectar", async () => await ConnectAsync()),
        ]);

        _hint.Text = Hint;
        Padding = new Padding(8);
        Controls.Add(_list);
        Controls.Add(buttons);
        Controls.Add(_hint);

        foreach (var device in _devices) AddItem(device);
        _timer.Tick += (_, _) => CheckAll();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        CheckAll();
        _timer.Start();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }

    private ListViewItem? Selected => _list.SelectedItems.Count > 0 ? _list.SelectedItems[0] : null;

    private void AddItem(Device device)
    {
        var item = new ListViewItem([device.Name, device.Address, ""]) { Tag = device, UseItemStyleForSubItems = false };
        SetStatus(item, DeviceStatus.Checking);
        _list.Items.Add(item);
    }

    private static void SetStatus(ListViewItem item, DeviceStatus status)
    {
        var (text, color) = status switch
        {
            DeviceStatus.Online => ("● Online", Color.Green),
            DeviceStatus.NoAccess => ("● Ligado, sem acesso", Color.DarkOrange),
            DeviceStatus.Offline => ("● Offline", Color.Firebrick),
            _ => ("Verificando...", Color.Gray),
        };
        item.SubItems[2].Text = text;
        item.SubItems[2].ForeColor = color;
    }

    private void CheckAll()
    {
        foreach (ListViewItem item in _list.Items) Check(item);
    }

    private async void Check(ListViewItem item)
    {
        var device = (Device)item.Tag!;
        if (!_checking.Add(device)) return;
        var (address, port) = (device.Address, device.Port);
        var status = await DeviceProbe.CheckAsync(address, port);
        _checking.Remove(device);
        if (IsDisposed || item.ListView is null) return;
        if (device.Address == address && device.Port == port) SetStatus(item, status);
    }

    private void Add()
    {
        using var dialog = new DeviceDialog();
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
        var device = new Device();
        dialog.CopyTo(device);
        _devices.Add(device);
        AddItem(device);
        Save();
        Check(_list.Items[_list.Items.Count - 1]);
    }

    private void Edit()
    {
        if (Selected is not { } item) return;
        var device = (Device)item.Tag!;
        using var dialog = new DeviceDialog(device);
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
        dialog.CopyTo(device);
        item.Text = device.Name;
        item.SubItems[1].Text = device.Address;
        SetStatus(item, DeviceStatus.Checking);
        Save();
        Check(item);
    }

    private void Remove()
    {
        if (Selected is not { } item) return;
        var device = (Device)item.Tag!;
        if (MessageBox.Show(FindForm(), $"Remover \"{device.Name}\" da lista?", "MTDesk",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        _devices.Remove(device);
        item.Remove();
        Save();
    }

    private void Save()
    {
        try { Storage.Save(Device.FileName, _devices); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Warn($"Não consegui salvar a lista: {e.Message}");
        }
    }

    private async Task ConnectAsync()
    {
        if (_connecting || Selected is not { } item) return;
        var device = (Device)item.Tag!;
        var password = Storage.Unprotect(device.ProtectedPassword);
        if (password.Length == 0)
        {
            Warn("Não consegui ler a senha salva. Edite o PC e digite a senha de novo.");
            return;
        }

        _connecting = true;
        _hint.Text = $"Conectando em {device.Name}...";
        try
        {
            var connection = await RemoteConnection.ConnectAsync(device.Address, device.Port, password);
            new RemoteForm(connection, device.Name).Show();
        }
        catch (Exception e) when (e is IOException or SocketException or InvalidDataException or ArgumentException)
        {
            Warn(e.Message);
        }
        finally
        {
            _connecting = false;
            _hint.Text = Hint;
        }
    }

    private void Warn(string message) =>
        MessageBox.Show(FindForm(), message, "MTDesk", MessageBoxButtons.OK, MessageBoxIcon.Warning);

    private static Button MakeButton(string text, Action action)
    {
        var button = new Button { Text = text, AutoSize = true };
        button.Click += (_, _) => action();
        return button;
    }
}
