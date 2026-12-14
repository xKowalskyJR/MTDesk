using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using MTDesk.Client;
using MTDesk.Host;

namespace MTDesk;

public sealed class MainForm : Form
{
    private readonly Label _network = new() { AutoSize = true, MaximumSize = new Size(330, 0), Anchor = AnchorStyles.Left };
    private readonly Button _changeNetwork = new() { Text = "Trocar rede", AutoSize = true };
    private readonly TextBox _hostPassword = new() { UseSystemPasswordChar = true, Width = 220 };
    private readonly NumericUpDown _hostPort = new() { Minimum = 1, Maximum = 65535, Value = Protocol.DefaultPort, Width = 100 };
    private readonly Button _allow = new() { Text = "Permitir acesso", AutoSize = true };
    private readonly CheckBox _startup = new() { Text = "Iniciar com o Windows já permitindo acesso", AutoSize = true, Margin = new Padding(3, 8, 3, 3) };
    private readonly Label _status = new() { AutoSize = true, Text = "Acesso desligado." };
    private readonly ListBox _log = new() { Width = 420, Height = 80, HorizontalScrollbar = true };
    private readonly Button _update = new() { Text = "Verificar atualizações", AutoSize = true, Dock = DockStyle.Right };
    private readonly System.Windows.Forms.Timer _networkTimer = new() { Interval = 5000 };
    private readonly Settings _settings = Settings.Load();
    private readonly Updater _updater = new();
    private readonly bool _autostart;

    private HostServer? _server;
    private SessionNotice? _notice;
    private bool _loading;
    private bool _updating;
    private bool _scanning;
    private bool _choosing;

    public MainForm(bool autostart = false)
    {
        _autostart = autostart;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.75f);
        Text = "MTDesk";
        Icon = AppIcon.Value;
        ClientSize = new Size(460, 470);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        if (autostart) WindowState = FormWindowState.Minimized;

        var networkRow = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
        networkRow.Controls.AddRange([_network, _changeNetwork]);

        var panel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            Padding = new Padding(12),
        };
        panel.Controls.AddRange([
            networkRow,
            Caption($"Senha (mínimo {Protocol.MinPasswordLength} caracteres)"), _hostPassword,
            Caption("Porta"), _hostPort,
            _startup, _allow, _status, _log,
        ]);

        var connectTab = new TabPage("Conectar") { UseVisualStyleBackColor = true };
        connectTab.Controls.Add(new DeviceList { Dock = DockStyle.Fill });
        var hostTab = new TabPage("Permitir acesso") { UseVisualStyleBackColor = true };
        hostTab.Controls.Add(panel);

        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(connectTab);
        tabs.TabPages.Add(hostTab);

        var footer = new Panel { Dock = DockStyle.Bottom, Height = 38, Padding = new Padding(8, 5, 8, 5) };
        footer.Controls.Add(new Label
        {
            Text = $"Versão {Updater.CurrentVersion}",
            Dock = DockStyle.Left,
            AutoSize = true,
            Padding = new Padding(0, 5, 0, 0),
        });
        footer.Controls.Add(_update);

        Controls.Add(tabs);
        Controls.Add(footer);

        _loading = true;
        _startup.Checked = _settings.StartWithWindows;
        if (_settings.StartWithWindows)
        {
            _hostPort.Value = Math.Clamp(_settings.Port, 1, 65535);
            _hostPassword.Text = Storage.Unprotect(_settings.ProtectedPassword);
        }
        _loading = false;

        _allow.Click += async (_, _) =>
        {
            if (_server is not null) StopServer();
            else if (_settings.Network is not null || await ChooseNetworkAsync()) await StartServerAsync(quiet: false);
        };
        _changeNetwork.Click += async (_, _) => await ChooseNetworkAsync();
        _startup.CheckedChanged += async (_, _) => await OnStartupChangedAsync();
        _update.Click += async (_, _) => await CheckForUpdatesAsync(manual: true);

        // No login a VPN pode demorar a subir.
        _network.Text = "Rede: procurando...";
        _networkTimer.Tick += async (_, _) => await RefreshNetworkAsync();
        _networkTimer.Start();
        Log.WatchWindow(this);
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Log.Step("janela aberta");
        if (_settings.Network is null && !_autostart) await ChooseNetworkAsync();
        else await RefreshNetworkAsync();

        if (_settings.StartWithWindows && _settings.Network is not null)
        {
            ApplyStartup(true); // atualiza o caminho caso o .exe tenha mudado de lugar
            await StartServerAsync(quiet: _autostart);
        }
        await CheckForUpdatesAsync(manual: false);
    }

    public void BringUp()
    {
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Show();
        Activate();
    }

    private async Task<bool> ChooseNetworkAsync()
    {
        if (_choosing) return false;
        _choosing = true;
        try
        {
            Log.Step("procurando redes");
            var addresses = await Task.Run(Network.Scan);
            Log.Step("escolha de rede");
            using var dialog = new NetworkDialog(_settings.Network, _settings.CustomAddress, addresses);
            if (dialog.ShowDialog(this) != DialogResult.OK) return false;
            _settings.Network = dialog.Mode;
            _settings.CustomAddress = dialog.Mode == NetworkMode.Custom ? dialog.CustomAddress : "";
            SaveSettings();
            Log.Step($"rede escolhida: {dialog.Mode}");
            ShowNetwork(addresses);
            return true;
        }
        finally { _choosing = false; }
    }

    private async Task RefreshNetworkAsync()
    {
        if (_scanning || _choosing) return;
        _scanning = true;
        try
        {
            var addresses = await Task.Run(Network.Scan);
            if (!IsDisposed) ShowNetwork(addresses);
        }
        catch (System.Net.NetworkInformation.NetworkInformationException e)
        {
            Log.Write($"falha ao listar redes: {e.Message}");
        }
        finally { _scanning = false; }
    }

    private void ShowNetwork(List<LocalAddress> addresses)
    {
        if (_settings.Network is not { } mode)
        {
            _network.Text = "Rede: não escolhida";
            return;
        }
        var address = mode == NetworkMode.Custom
            ? addresses.FirstOrDefault(a => a.Address.ToString() == _settings.CustomAddress)?.Address
            : Network.FindVpnAddress(mode, addresses);
        _network.Text = $"Rede: {Network.Name(mode)}\nIP deste PC: {address?.ToString() ?? "rede não encontrada"}";
    }

    private async Task OnStartupChangedAsync()
    {
        if (_loading) return;

        if (!_startup.Checked)
        {
            _settings.StartWithWindows = false;
            _settings.ProtectedPassword = "";
            SaveSettings();
            ApplyStartup(false);
            return;
        }

        bool valid = _hostPassword.Text.Length >= Protocol.MinPasswordLength;
        if (!valid) Warn($"Primeiro escolha uma senha com pelo menos {Protocol.MinPasswordLength} caracteres.");
        if (!valid || (_settings.Network is null && !await ChooseNetworkAsync()))
        {
            _loading = true;
            _startup.Checked = false;
            _loading = false;
            return;
        }

        RememberHost();
        ApplyStartup(true);
        if (_server is null) await StartServerAsync(quiet: false);
    }

    private void RememberHost()
    {
        _settings.StartWithWindows = true;
        _settings.Port = (int)_hostPort.Value;
        _settings.ProtectedPassword = Storage.Protect(_hostPassword.Text);
        SaveSettings();
    }

    private void SaveSettings()
    {
        try { _settings.Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AddLog($"Não consegui salvar a configuração: {e.Message}");
        }
    }

    private void ApplyStartup(bool enabled)
    {
        try { Startup.Set(enabled); }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            AddLog($"Não consegui mudar a inicialização do Windows: {e.Message}");
        }
    }

    private async Task StartServerAsync(bool quiet)
    {
        void Fail(string message)
        {
            if (quiet) AddLog(message);
            else Warn(message);
        }

        if (_server is not null || !_allow.Enabled || _settings.Network is not { } mode) return;
        if (_hostPassword.Text.Length < Protocol.MinPasswordLength)
        {
            Fail($"Escolha uma senha com pelo menos {Protocol.MinPasswordLength} caracteres.");
            return;
        }

        int port = (int)_hostPort.Value;
        string password = _hostPassword.Text;
        IPAddress.TryParse(_settings.CustomAddress, out var custom);
        _allow.Enabled = _changeNetwork.Enabled = false;
        Log.Step("permitindo acesso");
        try
        {
            var server = await Task.Run(() => new HostServer(port, password,
                (local, remote) => Network.IsAllowed(mode, custom, local, remote)));
            server.Log += text => Post(() => AddLog(text));
            server.SessionStarted += address => Post(() =>
            {
                if (server != _server) return;
                _notice?.Close();
                Log.Step("abrindo aviso de sessão");
                _notice = new SessionNotice(address, server.DisconnectSession);
                _notice.Show();
                Log.Step($"em sessão, {Screen.PrimaryScreen!.Bounds.Size} a {DeviceDpi} dpi");
            });
            server.SessionEnded += () => Post(() =>
            {
                _notice?.Close();
                _notice = null;
            });
            server.Start();
            _server = server;
        }
        catch (SocketException e)
        {
            _changeNetwork.Enabled = true;
            Fail($"Não foi possível abrir a porta {port}: {e.Message}");
            return;
        }
        finally { _allow.Enabled = true; }

        if (_startup.Checked) RememberHost();

        // Impede o PC de dormir ou apagar a tela enquanto aceita conexões.
        SetThreadExecutionState(0x80000000 | 0x00000001 | 0x00000002);
        _hostPassword.Enabled = _hostPort.Enabled = false;
        _allow.Text = "Parar";
        _status.Text = $"Aguardando conexão na porta {port}.";
        _status.ForeColor = Color.DarkGreen;
    }

    private void StopServer()
    {
        _server?.Dispose();
        _server = null;
        _notice?.Close();
        _notice = null;
        SetThreadExecutionState(0x80000000);
        _hostPassword.Enabled = _hostPort.Enabled = _changeNetwork.Enabled = true;
        _allow.Text = "Permitir acesso";
        _status.Text = "Acesso desligado.";
        _status.ForeColor = ForeColor;
    }

    private async Task CheckForUpdatesAsync(bool manual)
    {
        if (_updating) return;
        if (!_updater.IsConfigured)
        {
            if (manual) Inform("Esta compilação não tem um repositório de atualização configurado.");
            return;
        }

        _updating = true;
        _update.Enabled = false;
        try
        {
            Log.Step("verificando atualização");
            var release = await Task.Run(_updater.CheckAsync);
            Log.Step("atualização verificada");
            if (release is null)
            {
                if (manual) Inform("Você já está na versão mais recente.");
                return;
            }

            // Iniciado junto com o Windows não há ninguém para responder, então instala direto.
            bool unattended = _autostart && !manual;
            if (!unattended && MessageBox.Show(this, $"A versão {release.Version} está disponível. Atualizar agora?",
                    "MTDesk", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            if (unattended && _server?.HasSession == true) return;

            _update.Text = "Baixando...";
            await Task.Run(() => _updater.InstallAsync(release, Environment.ProcessPath!));
            StopServer();
            Updater.Restart(_autostart);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException
            or UnauthorizedAccessException or InvalidDataException or JsonException or KeyNotFoundException)
        {
            if (manual) Warn($"Não foi possível atualizar: {e.Message}");
            else AddLog($"Não foi possível verificar atualizações: {e.Message}");
        }
        finally
        {
            _updating = false;
            _update.Enabled = true;
            _update.Text = "Verificar atualizações";
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _networkTimer.Dispose();
        StopServer();
        base.OnFormClosed(e);
    }

    private void AddLog(string text)
    {
        Log.Write(text);
        _log.Items.Insert(0, $"{DateTime.Now:HH:mm:ss}  {text}");
        while (_log.Items.Count > 100) _log.Items.RemoveAt(_log.Items.Count - 1);
    }

    private void Post(Action action)
    {
        try
        {
            if (IsHandleCreated && !IsDisposed) BeginInvoke(action);
        }
        catch (InvalidOperationException) { }
    }

    private void Inform(string message) =>
        MessageBox.Show(this, message, "MTDesk", MessageBoxButtons.OK, MessageBoxIcon.Information);

    private void Warn(string message) =>
        MessageBox.Show(this, message, "MTDesk", MessageBoxButtons.OK, MessageBoxIcon.Warning);

    private static Label Caption(string text) => new() { AutoSize = true, Text = text, Margin = new Padding(3, 10, 3, 0) };

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);
}
