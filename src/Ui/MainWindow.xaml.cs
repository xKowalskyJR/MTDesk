using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MTDesk.Host;

namespace MTDesk.Ui;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _networkTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly Settings _settings = Settings.Load();
    private readonly Updater _updater = new();
    private readonly bool _autostart;

    private HostServer? _server;
    private NoticeWindow? _notice;
    private bool _loading;
    private bool _starting;
    private bool _updating;
    private bool _scanning;
    private bool _choosing;

    public MainWindow(bool autostart = false)
    {
        _autostart = autostart;
        InitializeComponent();
        WindowTheme.DarkTitleBar(this);
        InitializeDevices();
        if (autostart) WindowState = WindowState.Minimized;

        VersionText.Text = $"Versão {Updater.CurrentVersion}";
        PasswordCaption.Text = $"Senha (mínimo {Protocol.MinPasswordLength} caracteres)";
        PortInput.Text = Protocol.DefaultPort.ToString();
        NetworkText.Text = "Rede: procurando...";
        ShowServerState(null);

        _loading = true;
        StartupCheck.IsChecked = _settings.StartWithWindows;
        if (_settings.StartWithWindows)
        {
            PortInput.Text = Math.Clamp(_settings.Port, 1, 65535).ToString();
            PasswordInput.Password = Storage.Unprotect(_settings.ProtectedPassword);
        }
        _loading = false;

        DevicesTab.Checked += (_, _) => ShowPage(devices: true);
        HostTab.Checked += (_, _) => ShowPage(devices: false);
        AllowButton.Click += async (_, _) =>
        {
            if (_server is not null) StopServer();
            else if (_settings.Network is not null || await ChooseNetworkAsync()) await StartServerAsync(quiet: false);
        };
        NetworkButton.Click += async (_, _) => await ChooseNetworkAsync();
        StartupCheck.Click += async (_, _) => await OnStartupChangedAsync();
        UpdateButton.Click += async (_, _) => await CheckForUpdatesAsync(manual: true);
        PortInput.PreviewTextInput += (_, e) => e.Handled = !e.Text.All(char.IsAsciiDigit);

        _networkTimer.Tick += async (_, _) => await RefreshNetworkAsync();
        ContentRendered += OnShown;
        Closed += (_, _) =>
        {
            _networkTimer.Stop();
            StopDevices();
            StopServer();
        };
    }

    public void BringUp()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        Activate();
    }

    private bool _shown;

    private async void OnShown(object? sender, EventArgs e)
    {
        if (_shown) return;
        _shown = true;
        Log.Step("janela aberta");
        Log.WatchWindow(Dispatcher);
        _networkTimer.Start();
        StartDevices();

        if (_settings.Network is null && !_autostart) await ChooseNetworkAsync();
        else await RefreshNetworkAsync();

        if (_settings.StartWithWindows && _settings.Network is not null)
        {
            ApplyStartup(true); // atualiza o caminho caso o .exe tenha mudado de lugar
            await StartServerAsync(quiet: _autostart);
        }
        await CheckForUpdatesAsync(manual: false);
    }

    // Janela iniciada minimizada não dispara ContentRendered.
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (_autostart) Dispatcher.BeginInvoke(() => OnShown(this, EventArgs.Empty), DispatcherPriority.ApplicationIdle);
    }

    private void ShowPage(bool devices)
    {
        DevicesPage.Visibility = devices ? Visibility.Visible : Visibility.Collapsed;
        HostPage.Visibility = devices ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowServerState(int? port)
    {
        bool on = port is not null;
        PasswordInput.IsEnabled = PortInput.IsEnabled = NetworkButton.IsEnabled = !on;
        AllowButton.Content = on ? "Parar" : "Permitir acesso";
        StatusText.Text = on ? $"Aguardando conexão na porta {port}." : "Acesso desligado.";
        StatusDot.Fill = on ? Brushes.LimeGreen : Brushes.Gray;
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
            var dialog = new NetworkWindow(_settings.Network, _settings.CustomAddress, addresses) { Owner = this };
            if (dialog.ShowDialog() != true) return false;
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
            ShowNetwork(await Task.Run(Network.Scan));
        }
        catch (NetworkInformationException e)
        {
            Log.Write($"falha ao listar redes: {e.Message}");
        }
        finally { _scanning = false; }
    }

    private void ShowNetwork(List<LocalAddress> addresses)
    {
        if (_settings.Network is not { } mode)
        {
            NetworkText.Text = "Rede: não escolhida";
            return;
        }
        var address = mode == NetworkMode.Custom
            ? addresses.FirstOrDefault(a => a.Address.ToString() == _settings.CustomAddress)?.Address
            : Network.FindVpnAddress(mode, addresses);
        NetworkText.Text = $"Rede: {Network.Name(mode)}\nIP deste PC: {address?.ToString() ?? "rede não encontrada"}";
    }

    private async Task OnStartupChangedAsync()
    {
        if (_loading) return;

        if (StartupCheck.IsChecked != true)
        {
            _settings.StartWithWindows = false;
            _settings.ProtectedPassword = "";
            SaveSettings();
            ApplyStartup(false);
            return;
        }

        bool valid = PasswordInput.Password.Length >= Protocol.MinPasswordLength && TryGetPort(out _);
        if (!valid) Warn($"Primeiro escolha uma senha com pelo menos {Protocol.MinPasswordLength} caracteres e uma porta válida.");
        if (!valid || (_settings.Network is null && !await ChooseNetworkAsync()))
        {
            StartupCheck.IsChecked = false;
            return;
        }

        RememberHost();
        ApplyStartup(true);
        if (_server is null) await StartServerAsync(quiet: false);
    }

    private bool TryGetPort(out int port) => int.TryParse(PortInput.Text, out port) && port is > 0 and <= 65535;

    private void RememberHost()
    {
        if (!TryGetPort(out int port)) return;
        _settings.StartWithWindows = true;
        _settings.Port = port;
        _settings.ProtectedPassword = Storage.Protect(PasswordInput.Password);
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

        if (_server is not null || _starting || _settings.Network is not { } mode) return;
        if (PasswordInput.Password.Length < Protocol.MinPasswordLength)
        {
            Fail($"Escolha uma senha com pelo menos {Protocol.MinPasswordLength} caracteres.");
            return;
        }
        if (!TryGetPort(out int port))
        {
            Fail("Informe uma porta entre 1 e 65535.");
            return;
        }

        string password = PasswordInput.Password;
        IPAddress.TryParse(_settings.CustomAddress, out var custom);
        _starting = true;
        AllowButton.IsEnabled = false;
        Log.Step("permitindo acesso");
        try
        {
            var server = await Task.Run(() => new HostServer(port, password,
                (local, remote) => Network.IsAllowed(mode, custom, local, remote)));
            server.Log += text => Dispatcher.BeginInvoke(() => AddLog(text));
            server.SessionStarted += address => Dispatcher.BeginInvoke(() =>
            {
                if (server != _server) return;
                Log.Step("abrindo aviso de sessão");
                _notice?.Close();
                _notice = new NoticeWindow(address, server.DisconnectSession);
                _notice.Show();
                Log.Step("em sessão");
            });
            server.SessionEnded += () => Dispatcher.BeginInvoke(CloseNotice);
            server.Start();
            _server = server;
        }
        catch (SocketException e)
        {
            Fail($"Não foi possível abrir a porta {port}: {e.Message}");
            return;
        }
        finally
        {
            _starting = false;
            AllowButton.IsEnabled = true;
        }

        if (StartupCheck.IsChecked == true) RememberHost();

        // Impede o PC de dormir ou apagar a tela enquanto aceita conexões.
        SetThreadExecutionState(0x80000000 | 0x00000001 | 0x00000002);
        ShowServerState(port);
    }

    private void StopServer()
    {
        _server?.Dispose();
        _server = null;
        CloseNotice();
        SetThreadExecutionState(0x80000000);
        ShowServerState(null);
    }

    private void CloseNotice()
    {
        _notice?.Close();
        _notice = null;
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
        UpdateButton.IsEnabled = false;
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
                    "MTDesk", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            if (unattended && _server?.HasSession == true) return;

            UpdateButton.Content = "Baixando...";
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
            UpdateButton.IsEnabled = true;
            UpdateButton.Content = "Verificar atualizações";
        }
    }

    private void AddLog(string text)
    {
        Log.Write(text);
        LogList.Items.Insert(0, $"{DateTime.Now:HH:mm:ss}  {text}");
        while (LogList.Items.Count > 100) LogList.Items.RemoveAt(LogList.Items.Count - 1);
    }

    private void Inform(string message) =>
        MessageBox.Show(this, message, "MTDesk", MessageBoxButton.OK, MessageBoxImage.Information);

    private void Warn(string message) =>
        MessageBox.Show(this, message, "MTDesk", MessageBoxButton.OK, MessageBoxImage.Warning);

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);
}
