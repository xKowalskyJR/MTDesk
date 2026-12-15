using System.Security.Cryptography;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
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
    private bool _loading;
    private bool _starting;
    private bool _updating;
    private bool _scanning;
    private bool _choosing;

    public MainWindow(bool autostart = false)
    {
        _autostart = autostart;
        Loc.Current.English = _settings.English;
        Appearance.Apply(_settings.LightTheme);
        InitializeComponent();
        InitializeAppearance();
        InitializeDevices();
        InitializeTray();
        if (autostart) WindowState = WindowState.Minimized;

        VersionText.Text = $"v{Updater.CurrentVersion}";
        PasswordCaption.Text = Loc.F("Senha (mínimo {0} caracteres)", Protocol.MinPasswordLength);
        NetworkText.Text = Loc.T("Detectando a rede...");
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

        DevicesTab.Checked += (_, _) => ShowPage(DevicesPage);
        HostTab.Checked += (_, _) => ShowPage(HostPage);
        SettingsTab.Checked += (_, _) => ShowPage(SettingsPage);
        LogTab.Checked += (_, _) => ShowPage(LogPage);
        AllowButton.Click += async (_, _) =>
        {
            if (_server is not null) StopServer();
            else if (_settings.Network is not null || await ChooseNetworkAsync()) await StartServerAsync(quiet: false);
        };
        NetworkButton.Click += async (_, _) => await ChangeNetworkAsync();
        StartupCheck.Click += async (_, _) => await OnStartupChangedAsync();
        CopyButton.Click += (_, _) => CopyAddress();
        GenerateButton.Click += async (_, _) => await GeneratePasswordAsync();
        KickButton.Click += (_, _) => _server?.DisconnectSession();
        PortInput.Text = _settings.Port.ToString();
        PortInput.LostFocus += (_, _) => ApplyPort();
        ShowReceiveFolder();
        FolderButton.Click += (_, _) => ChooseReceiveFolder();
        FolderResetButton.Click += (_, _) => SetReceiveFolder("");
        UpdateButton.Click += async (_, _) => await CheckForUpdatesAsync(manual: true);

        _networkTimer.Tick += async (_, _) =>
        {
            if (IsVisible && WindowState != WindowState.Minimized) await RefreshNetworkAsync();
        };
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
        // Vinda da bandeja, a janela abre no meio da área de trabalho, não no canto.
        if (!IsVisible || WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
            var area = SystemParameters.WorkArea;
            Left = area.Left + Math.Max(0, (area.Width - Width) / 2);
            Top = area.Top + Math.Max(0, (area.Height - Height) / 2);
        }
        Show();
        // Iniciada minimizada e escondida, a janela continua minimizada para o Windows mesmo depois de Show();
        // restaurar direto pelo sistema evita ela ficar só na barra de tarefas.
        var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero) ShowWindow(handle, 9);
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        if (handle != IntPtr.Zero) SetForegroundWindow(handle);
        Focus();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);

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
        // Aberto com o Windows a rede pode demorar a subir: tenta de novo até conseguir.
        if (!await CheckForUpdatesAsync(manual: false) && _autostart) await RetryUpdatesAsync();
    }

    private async Task RetryUpdatesAsync()
    {
        for (int attempt = 0; attempt < 30 && !_closed; attempt++)
        {
            await Task.Delay(TimeSpan.FromMinutes(attempt < 5 ? 1 : 10));
            if (_closed || await CheckForUpdatesAsync(manual: false)) return;
        }
    }

    // Janela iniciada minimizada não dispara ContentRendered.
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (_autostart) Dispatcher.BeginInvoke(() => OnShown(this, EventArgs.Empty), DispatcherPriority.ApplicationIdle);
    }

    private void ShowPage(UIElement page)
    {
        foreach (var other in new UIElement[] { DevicesPage, HostPage, SettingsPage, LogPage })
            other.Visibility = other == page ? Visibility.Visible : Visibility.Collapsed;
        if (page == HostPage) RefreshHostSummary();
    }

    private void InitializeAppearance()
    {
        (_settings.LightTheme ? LightOption : DarkOption).IsChecked = true;
        (_settings.English ? EnglishOption : PortugueseOption).IsChecked = true;
        DarkOption.Click += (_, _) => SetTheme(light: false);
        LightOption.Click += (_, _) => SetTheme(light: true);
        PortugueseOption.Click += async (_, _) => await SetLanguageAsync(english: false);
        EnglishOption.Click += async (_, _) => await SetLanguageAsync(english: true);
    }

    private void SetTheme(bool light)
    {
        _settings.LightTheme = light;
        SaveSettings();
        Appearance.Apply(light);
    }

    private async Task SetLanguageAsync(bool english)
    {
        _settings.English = english;
        SaveSettings();
        Loc.Current.English = english;
        PasswordCaption.Text = Loc.F("Senha (mínimo {0} caracteres)", Protocol.MinPasswordLength);
        ShowServerState(on: _server is not null);
        Hint.Text = Loc.T(DeviceHint);
        foreach (var row in _rows) row.Refresh();
        await RefreshNetworkAsync();
    }

    private void ShowServerState(bool on)
    {
        PasswordInput.IsEnabled = GenerateButton.IsEnabled = !on;
        AllowButton.Content = Loc.T(on ? "Desativar acesso" : "Permitir acesso");
        StatusText.Text = Loc.T(on ? "Aguardando conexão" : "Acesso desligado");
        StatusDot.Fill = on ? Brushes.LimeGreen : Brushes.Gray;
        UpdateHostHero();
    }

    // Cartão de status no alto de "Este computador".
    private void UpdateHostHero()
    {
        bool on = _server is not null;
        HeroDot.Fill = _visitor is not null ? Brushes.Orange : on ? Brushes.LimeGreen : Brushes.Gray;
        HeroTitle.Text = Loc.T(_visitor is not null ? "Acesso remoto em uso" : on ? "Acesso ligado" : "Acesso desligado");
        HeroText.Text = _visitor is not null ? Loc.F("{0} está conectado agora.", _visitor)
            : on ? Loc.T("Aguardando conexão. O outro computador usa o endereço e a senha abaixo.")
            : Loc.T("Enquanto estiver desligado, ninguém consegue se conectar a este computador.");
        KickButton.Visibility = _visitor is not null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshHostSummary()
    {
        PortText.Text = Loc.F("Porta {0}", _settings.Port);
        SummaryList.Children.Clear();
        void Row(string label, string value, bool on)
        {
            var row = new DockPanel { Margin = new Thickness(0, 5, 0, 5) };
            var state = new StackPanel { Orientation = Orientation.Horizontal };
            state.Children.Add(new Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 1, 8, 0), Fill = on ? Brushes.LimeGreen : Brushes.Gray });
            state.Children.Add(new TextBlock { Text = value });
            DockPanel.SetDock(state, Dock.Right);
            row.Children.Add(state);
            row.Children.Add(new TextBlock { Text = label, Foreground = (Brush)FindResource("Muted") });
            SummaryList.Children.Add(row);
        }
        string network = _settings.Network is { } mode ? Network.Name(mode) : Loc.T("Nenhuma rede escolhida");
        Row(Loc.T("Rede"), network, _settings.Network is not null);
        Row(Loc.T("Porta"), _settings.Port.ToString(), true);
        Row(Loc.T("Iniciar com o Windows"), Loc.T(_settings.StartWithWindows ? "Ligado" : "Desligado"), _settings.StartWithWindows);
        Row(Loc.T("Modo administrador"), Loc.T(AdminMode.Active ? "Ligado" : "Desligado"), AdminMode.Active);
        bool privacy = AdminMode.Active && _settings.PrivacyScreen;
        Row(Loc.T("Tela preta"), Loc.T(privacy ? "Ligado" : "Desligado"), privacy);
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
            var dialog = new NetworkWindow(_settings.Network, _settings.CustomAddress, addresses,
                _rows.Select(r => (r.Name, r.Address)).ToList(), running: _server is not null) { Owner = this };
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

    // Com o acesso ligado, trocar a rede reinicia o servidor sozinho: quem estava conectado cai e volta pela rede nova.
    private async Task ChangeNetworkAsync()
    {
        var before = (_settings.Network, _settings.CustomAddress);
        bool running = _server is not null;
        if (!await ChooseNetworkAsync() || !running || (_settings.Network, _settings.CustomAddress) == before) return;
        StopServer();
        await StartServerAsync(quiet: false);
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
            NetworkText.Text = Loc.T("Nenhuma rede escolhida");
            AddressText.Text = "-";
            return;
        }
        var address = mode == NetworkMode.Custom
            ? addresses.FirstOrDefault(a => a.Address.ToString() == _settings.CustomAddress)?.Address
            : Network.FindVpnAddress(mode, addresses);
        NetworkText.Text = Loc.F(address is null ? "{0}: rede não encontrada" : "Endereço deste computador na rede {0}", Network.Name(mode));
        AddressText.Text = address?.ToString() ?? "-";
        CopyButton.IsEnabled = address is not null;
    }

    private void ApplyPort()
    {
        if (int.TryParse(PortInput.Text, out int port) && port is >= 1 and <= 65535) _settings.Port = port;
        else Warn(Loc.T("Use um número de 1 a 65535 na porta."));
        PortInput.Text = _settings.Port.ToString();
        SaveSettings();
    }

    private void ShowReceiveFolder() => FolderText.Text = _settings.ReceiveFolder.Length > 0
        ? _settings.ReceiveFolder
        : Loc.T("Área de trabalho");

    private void ChooseReceiveFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = Loc.T("Pasta dos arquivos recebidos") };
        if (_settings.ReceiveFolder.Length > 0) dialog.InitialDirectory = _settings.ReceiveFolder;
        if (dialog.ShowDialog(this) == true) SetReceiveFolder(dialog.FolderName);
    }

    private void SetReceiveFolder(string folder)
    {
        _settings.ReceiveFolder = folder;
        if (_server is not null) _server.FilesFolder = folder;
        ShowReceiveFolder();
        SaveSettings();
    }

    // Letras e números sem os que se confundem (0/O, 1/l/I), para dar para digitar no outro PC.
    private async Task GeneratePasswordAsync()
    {
        const string alphabet = "ABCDEFGHJKMNPQRSTUVWXYZabcdefghjkmnpqrstuvwxyz23456789";
        var password = System.Security.Cryptography.RandomNumberGenerator.GetString(alphabet, 16);
        PasswordInput.Password = password;
        try { System.Windows.Clipboard.SetText(password); }
        catch (System.Runtime.InteropServices.COMException) { }
        var text = GenerateButton.Content;
        GenerateButton.Content = Loc.T("Senha nova copiada");
        GenerateButton.IsEnabled = false;
        await Task.Delay(2000);
        GenerateButton.Content = text;
        GenerateButton.IsEnabled = _server is null;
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
        if (!valid) Warn(Loc.F("Antes, defina em Este computador uma senha com pelo menos {0} caracteres.", Protocol.MinPasswordLength));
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
            AddLog(Loc.F("Não foi possível salvar a configuração: {0}", e.Message));
        }
    }

    private void ToggleAdminMode()
    {
        bool enable = AdminCheck.IsChecked == true;
        bool confirmed = enable
            ? Dialog.Confirm(this, Loc.T("Controlar programas de administrador?"),
                Loc.T("O MTDesk será instalado em Arquivos de Programas e passará a ser executado como administrador. Quem souber a senha terá controle de administrador deste computador."),
                Loc.T("Ativar"), Loc.T("Cancelar"))
            : Dialog.Confirm(this, Loc.T("Desligar o modo administrador?"),
                Loc.T("O controle remoto deixará de funcionar em programas elevados, como o Gerenciador de Tarefas."),
                Loc.T("Desligar"), Loc.T("Cancelar"));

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
            Dialog.Info(this, Loc.T("Modo administrador desligado"), Loc.F("Abra o MTDesk novamente em:\n{0}", source));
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
            Dialog.Info(this, Loc.T("Ative o modo administrador"),
                Loc.T("Para usar a tela preta, ligue antes \"Controlar programas de administrador\"."));
            return;
        }
        if (enable && !Dialog.Confirm(this, Loc.T("Ativar a tela preta?"),
                Loc.T("Enquanto houver alguém conectado, a tela deste computador fica preta. Para isso é instalado aqui um certificado, criado neste computador e removido quando a opção é desativada."),
                Loc.T("Ativar"), Loc.T("Cancelar")))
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
                Warn(Loc.F("Não foi possível remover a tela preta: {0}", e.Message));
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
            Warn(Loc.F("Não foi possível ativar a tela preta: {0}", e.Message));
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
            AddLog(Loc.F("Não foi possível alterar a inicialização do Windows: {0}", e.Message));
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
            Fail(Loc.F("Defina uma senha com pelo menos {0} caracteres.", Protocol.MinPasswordLength));
            return;
        }

        string password = PasswordInput.Password;
        // A senha guardada para o início com o Windows acompanha a que está valendo agora.
        if (_settings.StartWithWindows && Storage.Unprotect(_settings.ProtectedPassword) != password) RememberHost();
        IPAddress.TryParse(_settings.CustomAddress, out var custom);
        _starting = true;
        AllowButton.IsEnabled = false;
        Log.Step("permitindo acesso");
        try
        {
            var server = await Task.Run(() => new HostServer(_settings.Port, password,
                (local, remote) => Network.IsAllowed(mode, custom, local, remote))
            { FilesFolder = _settings.ReceiveFolder });
            server.Log += text => Dispatcher.BeginInvoke(() => AddLog(text));
            server.SessionStarted += address => Dispatcher.BeginInvoke(() =>
            {
                if (server != _server) return;
                ShowVisitor(address);
                Log.Step("em sessão");
            });
            server.SessionEnded += () => Dispatcher.BeginInvoke(() => ShowVisitor(null));
            server.Privacy = AdminMode.Active && _settings.PrivacyScreen;
            server.Start();
            _server = server;
        }
        catch (SocketException e)
        {
            Fail(Loc.F("Não foi possível permitir o acesso: {0}", e.Message));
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
        ShowVisitor(null);
        SetThreadExecutionState(0x80000000);
        ShowServerState(on: false);
    }


    private async Task<bool> CheckForUpdatesAsync(bool manual)
    {
        if (_updating) return true;
        if (!_updater.IsConfigured)
        {
            if (manual) Dialog.Info(this, Loc.T("Sem atualização automática"), Loc.T("Esta compilação não tem um repositório configurado."));
            return true;
        }

        _updating = true;
        ShowChecking(true);
        try
        {
            Log.Step("verificando atualização");
            var release = await Task.Run(_updater.CheckAsync);
            Log.Step("atualização verificada");
            if (release is null)
            {
                ShowChecking(false);
                _showUpToDate = manual;
                return true;
            }

            // Clicou no cartão: instala ali mesmo. Iniciado junto com o Windows não há ninguém para responder,
            // então também instala direto. A verificação automática com a janela aberta pergunta antes.
            if (manual) await InstallInCardAsync(release);
            else if (_autostart)
            {
                if (_server?.HasSession == true) return false; // tenta de novo mais tarde
                await Task.Run(() => _updater.InstallAsync(release, Environment.ProcessPath!));
            }
            else
            {
                ShowChecking(false);
                BringUp();
                if (new UpdateWindow(_updater, release) { Owner = this }.ShowDialog() != true) return true;
            }

            StopServer();
            Updater.Restart(_autostart);
            return true;
        }
        catch (Exception e) when (Updater.IsExpected(e))
        {
            if (manual) Dialog.Warn(this, Loc.T("Não foi possível verificar atualizações"), e.Message);
            else AddLog(Loc.F("Não foi possível verificar atualizações: {0}", e.Message));
            return false;
        }
        finally
        {
            _updating = false;
            ShowChecking(false);
            if (_showUpToDate)
            {
                _showUpToDate = false;
                _ = ShowUpToDateAsync();
            }
        }
    }

    private bool _showUpToDate;

    // "Nenhuma atualização" aparece no próprio cartão por alguns segundos, sem janela.
    private async Task ShowUpToDateAsync()
    {
        IdlePanel.Visibility = Visibility.Collapsed;
        CheckingPanel.Visibility = Visibility.Visible;
        UpdateBar.Visibility = Visibility.Collapsed;
        UpdateStatus.Margin = new Thickness(0);
        UpdateStatus.Text = Loc.F("Você está na versão mais recente ({0})", Updater.CurrentVersion);
        await Task.Delay(4000);
        if (_updating) return;
        UpdateStatus.Margin = new Thickness(0, 0, 0, 6);
        ShowChecking(false);
    }

    private void ShowChecking(bool checking)
    {
        UpdateBar.Visibility = Visibility.Visible;
        IdlePanel.Visibility = checking ? Visibility.Collapsed : Visibility.Visible;
        CheckingPanel.Visibility = checking ? Visibility.Visible : Visibility.Collapsed;
        UpdateButton.IsHitTestVisible = !checking;
        if (checking)
        {
            UpdateStatus.Text = Loc.T("Procurando atualização...");
            UpdateBar.IsIndeterminate = true;
        }
    }

    // O download e a troca do executável aparecem no próprio cartão.
    private async Task InstallInCardAsync(Release release)
    {
        const double MB = 1024 * 1024;
        UpdateStatus.Text = Loc.F("Atualizando para a versão {0}...", release.Version);
        var progress = new Progress<(long Done, long? Total)>(p =>
        {
            UpdateBar.IsIndeterminate = p.Total is null or 0;
            if (p.Total is > 0) UpdateBar.Value = 100.0 * p.Done / p.Total.Value;
            UpdateStatus.Text = p.Total is > 0 && p.Done >= p.Total
                ? Loc.T("Verificando a assinatura e instalando...")
                : p.Total is > 0
                    ? Loc.F("Atualizando... {0:F0} de {1:F0} MB", p.Done / MB, p.Total / MB)
                    : Loc.F("Atualizando... {0:F0} MB", p.Done / MB);
        });
        await Task.Run(() => _updater.InstallAsync(release, Environment.ProcessPath!, progress));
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

    private void Warn(string message) => Dialog.Warn(this, Loc.T("Atenção"), message);

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);
}
