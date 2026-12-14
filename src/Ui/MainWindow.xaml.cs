using System.Security.Cryptography;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MTDesk.Host;

using PrivacyScreen = MTDesk.Host.PrivacyScreen;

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
        InitializeDevices();
        InitializeTray();
        if (autostart) WindowState = WindowState.Minimized;

        VersionText.Text = $"Versão {Updater.CurrentVersion}";
        PasswordCaption.Text = $"Senha (mínimo {Protocol.MinPasswordLength} caracteres)";
        NetworkText.Text = "Detectando a rede...";
        ShowServerState(on: false);

        AdminCheck.IsChecked = AdminMode.Active;
        AdminCheck.Click += (_, _) => ToggleAdminMode();
        PrivacyCheck.IsChecked = AdminMode.Active && _settings.PrivacyScreen;
        PrivacyCheck.Click += async (_, _) => await TogglePrivacyAsync();

        _loading = true;
        StartupCheck.IsChecked = _settings.StartWithWindows;
        if (_settings.StartWithWindows)
        {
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
        CopyButton.Click += (_, _) => CopyAddress();
        UpdateButton.Click += async (_, _) => await CheckForUpdatesAsync(manual: true);

        _networkTimer.Tick += async (_, _) => await RefreshNetworkAsync();
        ContentRendered += OnShown;
        Closed += (_, _) =>
        {
            _closed = true;
            _networkTimer.Stop();
            StopDevices();
            StopServer();
            RemoveTrayIcon();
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
        if (_autostart && _settings.CloseToTray) Hide();
        Log.Step("janela aberta");
        Log.WatchWindow(Dispatcher);
        _networkTimer.Start();
        StartDevices();

        if (_settings.Network is null && !_autostart) await ChooseNetworkAsync();
        else await RefreshNetworkAsync();

        // Depois de uma atualização, a janela da tela preta precisa ser assinada de novo.
        if (AdminMode.Active && _settings.PrivacyScreen && !PrivacyScreen.Installed) await InstallPrivacyAsync();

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

    private void ShowServerState(bool on)
    {
        PasswordInput.IsEnabled = NetworkButton.IsEnabled = !on;
        AllowButton.Content = on ? "Desativar acesso" : "Permitir acesso";
        StatusText.Text = on ? "Aguardando conexão" : "Acesso desligado";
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
            NetworkText.Text = "Nenhuma rede escolhida";
            AddressText.Text = "-";
            return;
        }
        var address = mode == NetworkMode.Custom
            ? addresses.FirstOrDefault(a => a.Address.ToString() == _settings.CustomAddress)?.Address
            : Network.FindVpnAddress(mode, addresses);
        NetworkText.Text = address is null ? $"{Network.Name(mode)}: rede não encontrada" : $"Endereço deste computador na rede {Network.Name(mode)}";
        AddressText.Text = address?.ToString() ?? "-";
        CopyButton.IsEnabled = address is not null;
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

        bool valid = PasswordInput.Password.Length >= Protocol.MinPasswordLength;
        if (!valid) Warn($"Antes, defina uma senha com pelo menos {Protocol.MinPasswordLength} caracteres.");
        if (!valid || (_settings.Network is null && !await ChooseNetworkAsync()))
        {
            StartupCheck.IsChecked = false;
            return;
        }

        RememberHost();
        ApplyStartup(true);
        if (_server is null) await StartServerAsync(quiet: false);
    }

    private void RememberHost()
    {
        _settings.StartWithWindows = true;
        _settings.ProtectedPassword = Storage.Protect(PasswordInput.Password);
        SaveSettings();
    }

    private void SaveSettings()
    {
        try { _settings.Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AddLog($"Não foi possível salvar a configuração: {e.Message}");
        }
    }

    private void ToggleAdminMode()
    {
        bool enable = AdminCheck.IsChecked == true;
        bool confirmed = enable
            ? Dialog.Confirm(this, "Controlar programas de administrador?",
                "O MTDesk será instalado em Arquivos de Programas e passará a ser executado como administrador. " +
                "Quem souber a senha terá controle de administrador deste computador.", "Ativar", "Cancelar")
            : Dialog.Confirm(this, "Desligar o modo administrador?",
                "O controle remoto deixará de funcionar em programas elevados, como o Gerenciador de Tarefas.",
                "Desligar", "Cancelar");

        if (confirmed && enable && AdminMode.RequestInstall())
        {
            Exit(); // o processo elevado espera este sair
            return;
        }
        if (confirmed && !enable)
        {
            _settings.PrivacyScreen = false;
            SaveSettings();
            var source = AdminMode.Uninstall();
            Dialog.Info(this, "Modo administrador desligado", $"Abra o MTDesk novamente em:\n{source}");
            Exit();
            return;
        }
        AdminCheck.IsChecked = !enable;
    }

    private async Task TogglePrivacyAsync()
    {
        bool enable = PrivacyCheck.IsChecked == true;
        if (enable && !AdminMode.Active)
        {
            PrivacyCheck.IsChecked = false;
            Dialog.Info(this, "Ative o modo administrador",
                "Para usar a tela preta, marque antes \"Controlar programas de administrador\".");
            return;
        }
        if (enable && !Dialog.Confirm(this, "Ativar a tela preta?",
                "Enquanto houver alguém conectado, a tela deste computador fica preta. Para isso é instalado aqui " +
                "um certificado, criado neste computador e removido quando a opção é desativada.",
                "Ativar", "Cancelar"))
        {
            PrivacyCheck.IsChecked = false;
            return;
        }

        if (enable) enable = await InstallPrivacyAsync();
        else
        {
            try { PrivacyScreen.Remove(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
            {
                Warn($"Não foi possível remover a tela preta: {e.Message}");
            }
        }

        PrivacyCheck.IsChecked = enable;
        _settings.PrivacyScreen = enable;
        SaveSettings();
        if (_server is not null) _server.Privacy = enable;
    }

    private async Task<bool> InstallPrivacyAsync()
    {
        PrivacyCheck.IsEnabled = false;
        try
        {
            await Task.Run(PrivacyScreen.Install);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException
            or CryptographicException or System.ComponentModel.Win32Exception)
        {
            Log.Write($"tela preta: {e}");
            Warn($"Não foi possível ativar a tela preta: {e.Message}");
            return false;
        }
        finally
        {
            PrivacyCheck.IsEnabled = true;
        }
    }

    private void ApplyStartup(bool enabled)
    {
        try
        {
            if (AdminMode.Active)
            {
                Startup.Set(false);
                AdminMode.SetStartup(enabled);
            }
            else Startup.Set(enabled);
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException
            or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            AddLog($"Não foi possível alterar a inicialização do Windows: {e.Message}");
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
            Fail($"Defina uma senha com pelo menos {Protocol.MinPasswordLength} caracteres.");
            return;
        }

        string password = PasswordInput.Password;
        IPAddress.TryParse(_settings.CustomAddress, out var custom);
        _starting = true;
        AllowButton.IsEnabled = false;
        Log.Step("permitindo acesso");
        try
        {
            var server = await Task.Run(() => new HostServer(Protocol.DefaultPort, password,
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
            server.Privacy = AdminMode.Active && _settings.PrivacyScreen;
            server.PrivacyChanged += on => Dispatcher.BeginInvoke(() =>
            {
                // Mudado por quem está controlando: a caixa e a configuração acompanham.
                _settings.PrivacyScreen = on;
                PrivacyCheck.IsChecked = on;
                SaveSettings();
            });
            server.Start();
            _server = server;
        }
        catch (SocketException e)
        {
            Fail($"Não foi possível permitir o acesso: {e.Message}");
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
        ShowServerState(on: true);
    }

    private void StopServer()
    {
        _server?.Dispose();
        _server = null;
        CloseNotice();
        SetThreadExecutionState(0x80000000);
        ShowServerState(on: false);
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
            if (manual) Dialog.Info(this, "Sem atualização automática", "Esta compilação não tem um repositório configurado.");
            return;
        }

        _updating = true;
        ShowChecking(true);
        try
        {
            Log.Step("verificando atualização");
            var release = await Task.Run(_updater.CheckAsync);
            Log.Step("atualização verificada");
            ShowChecking(false);
            if (release is null)
            {
                if (manual) Dialog.Info(this, "Nenhuma atualização disponível", $"Você está usando a versão mais recente ({Updater.CurrentVersion}).");
                return;
            }

            // Iniciado junto com o Windows não há ninguém para responder, então instala direto.
            if (_autostart && !manual)
            {
                if (_server?.HasSession == true) return;
                await Task.Run(() => _updater.InstallAsync(release, Environment.ProcessPath!));
            }
            else
            {
                BringUp();
                if (new UpdateWindow(_updater, release) { Owner = this }.ShowDialog() != true) return;
            }

            StopServer();
            Updater.Restart(_autostart);
        }
        catch (Exception e) when (Updater.IsExpected(e))
        {
            if (manual) Dialog.Warn(this, "Não foi possível verificar atualizações", e.Message);
            else AddLog($"Não foi possível verificar atualizações: {e.Message}");
        }
        finally
        {
            _updating = false;
            ShowChecking(false);
        }
    }

    private void ShowChecking(bool checking)
    {
        UpdateButton.Visibility = checking ? Visibility.Collapsed : Visibility.Visible;
        CheckingPanel.Visibility = checking ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CopyAddress()
    {
        try { Clipboard.SetText(AddressText.Text); }
        catch (COMException) { } // outro programa está usando a área de transferência
    }

    private void AddLog(string text)
    {
        Log.Write(text);
        LogList.Items.Insert(0, $"{DateTime.Now:HH:mm:ss}  {text}");
        while (LogList.Items.Count > 100) LogList.Items.RemoveAt(LogList.Items.Count - 1);
    }

    private void Warn(string message) => Dialog.Warn(this, "Atenção", message);

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);
}
