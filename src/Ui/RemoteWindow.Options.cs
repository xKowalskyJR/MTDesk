using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;

namespace MTDesk.Ui;

public partial class RemoteWindow
{
    private const string OptionsFile = "viewer.json";
    private const byte FitWindow = 0, FitFill = 1, FitOriginal = 2;

    // Cerca de 200 ms de som; além disso é atraso, então o que sobra é descartado.
    private const int MaxQueuedSound = 20;

    private ViewerOptions _saved = new();
    private StreamOptions _options = StreamOptions.Default;
    private BlockingCollection<byte[]>? _sound;
    private HostFeatures _features;
    private PrivacyState _privacy;
    private ClipboardSync? _clipboard;
    private WindowChrome? _chrome;
    private WindowState _beforeFullScreen;

    private bool FullScreen => WindowStyle == WindowStyle.None;

    private void InitializeOptions()
    {
        _saved = Storage.Load<ViewerOptions>(OptionsFile);
        // A tela escolhida vale só para esta conexão.
        _options = _saved.Apply(StreamOptions.Default);

        Choices(QualityList, "quality", _options.Quality, v => _options with { Quality = v },
            (StreamOptions.Automatic, Loc.T("Automática")), (35, Loc.T("Baixa")), (65, Loc.T("Média")), (85, Loc.T("Alta")));
        Choices(ScaleList, "scale", _options.Scale, v => _options with { Scale = v },
            (50, "50%"), (75, "75%"), (100, Loc.T("Original")));
        Choices(FpsList, "fps", _options.Fps, v => _options with { Fps = v },
            (15, "15"), (30, "30"), (60, "60"), (StreamOptions.UnlimitedFps, Loc.T("Ilimitado")));
        FitChoices();
        ColorChoices();

        CursorCheck.IsChecked = _options.RemoteCursor;
        CursorCheck.Click += (_, _) => Change(_options with { RemoteCursor = CursorCheck.IsChecked == true });
        SoundCheck.IsChecked = _options.Audio;
        SoundCheck.Click += (_, _) => Change(_options with { Audio = SoundCheck.IsChecked == true });
        ClipboardCheck.IsChecked = _saved.Clipboard;
        ClipboardCheck.Click += (_, _) =>
        {
            _saved.Clipboard = ClipboardCheck.IsChecked == true;
            SaveOptions();
            ShareClipboard();
        };
        FullScreenCheck.Click += (_, _) =>
        {
            OptionsTab.IsChecked = false;
            SetFullScreen(FullScreenCheck.IsChecked == true);
        };
        ExitFullScreen.Click += (_, _) => SetFullScreen(false);
        ViewOnlyCheck.Click += (_, _) =>
        {
            if (_connection is { } link) link.InputBlocked = ViewOnlyCheck.IsChecked == true;
            if (ViewOnlyCheck.IsChecked == true) ReleaseAll();
        };
        Shortcut(AltTabButton, 0x12, 0x09);
        Shortcut(WinButton, 0x5B);
        Shortcut(TaskManagerButton, 0x11, 0x10, 0x1B);
        Shortcut(DesktopButton, 0x5B, 0x44);
        Shortcut(CloseWindowButton, 0x12, 0x73);
        RestartVideoButton.Click += (_, _) =>
        {
            RestartVideoButton.IsChecked = false;
            OptionsTab.IsChecked = false;
            _connection?.Send(Msg.KeyRequest);
        };
        PreviewMouseMove += (_, e) =>
        {
            if (!FullScreen) return;
            double top = e.GetPosition(this).Y;
            if (top < 6) ExitFullScreen.Visibility = Visibility.Visible;
            else if (top > 60) ExitFullScreen.Visibility = Visibility.Collapsed;
        };

        DisconnectButton.Click += (_, _) => Close();
        PrivacyButton.Click += (_, _) => TogglePrivacy();

        InitializeVideo();
        ShowFeatures(HostFeatures.None);
    }

    // Aperta as teclas na ordem e solta ao contrário, como um atalho de verdade.
    private void Shortcut(System.Windows.Controls.Primitives.ToggleButton button, params ushort[] keys)
    {
        button.Click += async (_, _) =>
        {
            button.IsChecked = false;
            OptionsTab.IsChecked = false;
            foreach (var vk in keys) SendKey(Described(vk), true);
            await Task.Delay(60);
            foreach (var vk in keys.Reverse()) SendKey(Described(vk), false);
        };
    }

    private static (ushort Vk, ushort Scan, bool Extended) Described(ushort vk) => vk switch
    {
        0x12 => (vk, 0x38, false),
        0x09 => (vk, 0x0F, false),
        0x5B => (vk, 0x5B, true),
        0x11 => (vk, 0x1D, false),
        0x10 => (vk, 0x2A, false),
        0x1B => (vk, 0x01, false),
        0x44 => (vk, 0x20, false),
        _ => (vk, 0x3E, false),
    };

    private void ListenOptions(Client.RemoteConnection connection)
    {
        connection.ScreensReceived += list => Dispatcher.BeginInvoke(() => ShowScreens(list));
        connection.SoundReceived += OnSound;
        connection.WallpaperReceived += picture =>
        {
            if (PreviewKey is null) return;
            Previews.SaveJpeg(PreviewKey, picture);
            _wallpaperSaved = true;
        };
        connection.FeaturesReceived += features => Dispatcher.BeginInvoke(() => ShowFeatures(features));
        connection.PrivacyReceived += state => Dispatcher.BeginInvoke(() => ShowPrivacy(state));
        connection.ClipboardReceived += data => _clipboard?.Set(data);
    }

    // As opções só valem depois que o outro PC manda a lista de telas.
    private void ShowScreens(string list)
    {
        var screens = list.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        int primary = Math.Max(0, Array.FindIndex(screens, s => s.EndsWith('*')));
        ScreenList.Children.Clear();
        foreach (var (screen, index) in screens.Take(StreamOptions.PrimaryScreen).Select((s, i) => (s, i)))
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock { Style = (Style)FindResource("Glyph"), Text = "", Margin = new Thickness(0, 0, 10, 0) });
            row.Children.Add(new TextBlock { Text = Loc.F(index == primary ? "Tela {0} ({1}), principal" : "Tela {0} ({1})", index + 1, screen.TrimEnd('*')) });
            var button = new RadioButton
            {
                Content = row,
                GroupName = $"screen{GetHashCode()}",
                IsChecked = index == primary,
                Style = (Style)FindResource("MenuChoice"),
            };
            button.Click += (_, _) => Change(_options with { Screen = (byte)index });
            ScreenList.Children.Add(button);
        }
        Tools.IsEnabled = true;
        Change(_options);
    }

    private void Choices(Panel panel, string group, byte current, Func<byte, StreamOptions> choose,
        params (byte Value, string Text)[] items)
    {
        foreach (var (value, text) in items)
        {
            var button = Pill(group, text, value == current);
            button.Click += (_, _) => Change(choose(value));
            panel.Children.Add(button);
        }
    }

    private RadioButton Pill(string group, string text, bool selected) => new()
    {
        Content = text,
        GroupName = $"{group}{GetHashCode()}",
        Focusable = false,
        IsChecked = selected,
        Style = (Style)FindResource("Tab"),
    };

    private void FitChoices()
    {
        foreach (var (value, text) in new[] { (FitWindow, Loc.T("Ajustar")), (FitFill, Loc.T("Esticar")), (FitOriginal, "1:1") })
        {
            var button = Pill("fit", text, value == _saved.Fit);
            button.Click += (_, _) =>
            {
                _saved.Fit = value;
                SaveOptions();
                ApplyFit();
            };
            FitList.Children.Add(button);
        }
        ApplyFit();
    }

    private static readonly (double Saturation, double Contrast)[] Colors = [(1, 1), (1.25, 1.06), (1.5, 1.12)];

    private void ColorChoices()
    {
        foreach (var (value, text) in new[] { ((byte)0, Loc.T("Normal")), ((byte)1, Loc.T("Vívida")), ((byte)2, Loc.T("Intensa")) })
        {
            var button = Pill("color", text, value == _saved.Color);
            button.ToolTip = Loc.T("Realça as cores da imagem remota, só neste computador.");
            button.Click += (_, _) =>
            {
                _saved.Color = value;
                SaveOptions();
                ApplyColor();
            };
            ColorList.Children.Add(button);
        }
        ApplyColor();
    }

    private void ApplyColor()
    {
        var (saturation, contrast) = Colors[Math.Min((int)_saved.Color, Colors.Length - 1)];
        Screen.Effect = _saved.Color == 0 ? null : ColorEffect.Create(saturation, contrast);
    }

    private void ApplyFit()
    {
        bool original = _saved.Fit == FitOriginal;
        Scroller.HorizontalScrollBarVisibility = Scroller.VerticalScrollBarVisibility =
            original ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        Screen.Stretch = _saved.Fit switch { FitFill => Stretch.Fill, FitOriginal => Stretch.None, _ => Stretch.Uniform };
        Screen.HorizontalAlignment = _saved.Fit == FitFill ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
        Screen.VerticalAlignment = _saved.Fit == FitFill ? VerticalAlignment.Stretch : VerticalAlignment.Center;
        // Em 1:1, um ponto do outro PC ocupa um ponto da tela, seja qual for a ampliação do Windows.
        var scale = VisualTreeHelper.GetDpi(this);
        Screen.LayoutTransform = original ? new ScaleTransform(1 / scale.DpiScaleX, 1 / scale.DpiScaleY) : Transform.Identity;
    }

    private void SetFullScreen(bool full)
    {
        if (full == FullScreen) return;
        FullScreenCheck.IsChecked = full;
        if (full)
        {
            _beforeFullScreen = WindowState;
            _chrome = WindowChrome.GetWindowChrome(this);
            WindowChrome.SetWindowChrome(this, null);
            Bar.Visibility = Visibility.Collapsed;
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
        }
        else
        {
            ExitFullScreen.Visibility = Visibility.Collapsed;
            Bar.Visibility = Visibility.Visible;
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            WindowChrome.SetWindowChrome(this, _chrome);
            WindowState = _beforeFullScreen;
        }
    }

    private void ShowFeatures(HostFeatures features)
    {
        _features = features;
        bool extras = features.HasFlag(HostFeatures.Extras);
        var update = Loc.T("Atualize o MTDesk no computador remoto para usar este recurso.");
        FilesButton.IsEnabled = ClipboardCheck.IsEnabled = extras;
        FilesButton.ToolTip = extras ? Loc.T("Envia para a área de trabalho do outro computador. Também dá para arrastar.") : update;
        PrivacyButton.IsEnabled = features.HasFlag(HostFeatures.PrivacyAllowed);
        PrivacyButton.ToolTip = !extras ? update
            : Loc.T(PrivacyButton.IsEnabled ? "Liga ou desliga a tela preta no computador remoto."
                : "Para usar a tela preta, ative o modo administrador no computador remoto.");
        ShareClipboard();
        ApplyTransmission();
        if (SendWhenReady && extras)
        {
            SendWhenReady = false;
            Dispatcher.BeginInvoke(PickFiles);
        }
    }

    private void ShareClipboard()
    {
        bool wanted = _saved.Clipboard && _features.HasFlag(HostFeatures.Extras);
        if (wanted == (_clipboard is not null)) return;
        if (wanted)
        {
            _clipboard = new ClipboardSync(Dispatcher, data => _connection?.Send(Msg.Clipboard, data));
        }
        else
        {
            _clipboard!.Dispose();
            _clipboard = null;
        }
        _connection?.Send(Msg.ClipboardSync, [(byte)(wanted ? 1 : 0)]);
    }

    private void TogglePrivacy()
    {
        bool enable = _privacy != PrivacyState.Active;
        if (enable && !_features.HasFlag(HostFeatures.PrivacyInstalled))
        {
            if (!Dialog.Confirm(this, Loc.T("Ativar a tela preta?"),
                    Loc.T("A tela do computador remoto fica preta enquanto houver alguém conectado. Para isso é instalado nele um certificado, criado lá mesmo e removido quando a opção é desativada."),
                    Loc.T("Ativar"), Loc.T("Cancelar")))
                return;
        }
        PrivacyButton.IsEnabled = false; // até o outro PC responder
        _connection?.Send(Msg.SetPrivacy, [(byte)(enable ? 1 : 0)]);
    }

    private void ShowPrivacy(PrivacyState state)
    {
        // Alguém diante do outro computador digitou a senha e desligou a tela preta.
        bool unlocked = state == PrivacyState.Unlocked;
        if (unlocked) state = PrivacyState.Off;
        _privacy = state;
        PrivacyDot.Fill = state switch
        {
            PrivacyState.Active => Brushes.LimeGreen,
            PrivacyState.Failed => Brushes.OrangeRed,
            _ => Brushes.Gray,
        };

        if (state == PrivacyState.Active) _features |= HostFeatures.PrivacyInstalled;
        else if (state == PrivacyState.Off) _features &= ~HostFeatures.PrivacyInstalled;
        PrivacyButton.IsEnabled = _features.HasFlag(HostFeatures.PrivacyAllowed);
        ShowBanner(state switch
        {
            PrivacyState.Active => Loc.T("Tela preta ativa no computador remoto"),
            PrivacyState.Failed => Loc.T("A tela preta falhou: a tela remota está visível"),
            _ => unlocked ? Loc.T("Tela preta desativada por quem está diante do computador remoto")
                : _bannerShown ? Loc.T("Tela preta desligada") : null,
        });
        if (unlocked)
        {
            System.Media.SystemSounds.Exclamation.Play();
            FlashWindow();
        }
        if (state == PrivacyState.Failed)
            Dialog.Warn(this, Loc.T("Tela preta inativa"),
                Loc.T("A tela do computador remoto está visível para quem estiver diante dele."));
    }

    private void FlashWindow()
    {
        var info = new FlashInfo { Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<FlashInfo>(),
            Window = new System.Windows.Interop.WindowInteropHelper(this).Handle, Flags = 3 | 12, Count = 5 };
        FlashWindowEx(ref info);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct FlashInfo { public uint Size; public IntPtr Window; public uint Flags; public uint Count; public uint Timeout; }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool FlashWindowEx(ref FlashInfo info);

    private void SaveOptions()
    {
        try { Storage.Save(OptionsFile, _saved); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Write($"não salvei as opções da tela remota: {e.Message}");
        }
    }

    private void Change(StreamOptions options)
    {
        _options = options;
        _connection?.Send(Msg.Options, options.ToBytes());
        if (!options.Audio) StopSound();
        _saved.Take(options);
        SaveOptions();
    }

    private void OnSound(byte[] chunk)
    {
        if (!_options.Audio) return;
        var queue = _sound;
        if (queue is null)
        {
            queue = _sound = new BlockingCollection<byte[]>();
            new Thread(() =>
            {
                try { Audio.Play(queue); }
                catch (Exception e) when (e is COMException or InvalidCastException)
                {
                    Log.Write($"não foi possível reproduzir o áudio: {e.Message}");
                }
            })
            { IsBackground = true, Name = "som" }.Start();
        }
        try
        {
            if (queue.Count < MaxQueuedSound) queue.Add(chunk);
        }
        catch (InvalidOperationException) { }
    }

    private void StopSound()
    {
        _sound?.CompleteAdding();
        _sound = null;
    }
}

public sealed class ViewerOptions
{
    public byte Quality { get; set; } = StreamOptions.Automatic;
    public byte Fps { get; set; } = StreamOptions.Default.Fps;
    public byte Scale { get; set; } = StreamOptions.Default.Scale;
    public bool RemoteCursor { get; set; } = StreamOptions.Default.RemoteCursor;
    public bool Audio { get; set; }
    public bool Clipboard { get; set; } = true;
    public byte Fit { get; set; }
    public bool Overlay { get; set; }
    public bool OverlayInline { get; set; }
    public byte Transmission { get; set; }
    public byte Color { get; set; }

    public StreamOptions Apply(StreamOptions options) =>
        options with { Quality = Quality, Fps = Fps, Scale = Scale, RemoteCursor = RemoteCursor, Audio = Audio };

    public void Take(StreamOptions o) =>
        (Quality, Fps, Scale, RemoteCursor, Audio) = (o.Quality, o.Fps, o.Scale, o.RemoteCursor, o.Audio);
}
