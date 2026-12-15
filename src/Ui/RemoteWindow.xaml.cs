using System.Buffers.Binary;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MTDesk.Client;
using MouseButtons = System.Windows.Forms.MouseButtons;

namespace MTDesk.Ui;

public partial class RemoteWindow : Window
{
    private const int WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
    private const int WM_MOUSEHWHEEL = 0x20E;

    // Só existe depois que o outro PC aceita; até lá a janela mostra "Conectando...".
    private RemoteConnection? _connection;
    private bool _ended;
    private readonly string _title;
    private readonly HashSet<(ushort Vk, ushort Scan, bool Extended)> _keys = new();
    private readonly HashSet<MouseButtons> _buttons = new();
    private (ushort X, ushort Y) _last;
    private IntPtr _handle;
    private WriteableBitmap? _canvas;
    private volatile bool _wallpaperSaved;

    // Com que chave guardar a última imagem, para o cartão do computador.
    public string? PreviewKey { get; set; }

    // A conexão falhou: quem abriu a janela fecha e mostra o motivo.
    public event Action<string>? ConnectionFailed;

    // A conexão caiu com a tela já aberta. Se alguém ouvir, a janela fecha em silêncio e esse alguém tenta voltar.
    public event Action<string>? ConnectionLost;

    public RemoteWindow(Task<RemoteConnection> pending, string name)
    {
        // Fechada antes de a conexão terminar (ou de ligar a ela): quando chegar, é descartada.
        Closed += (_, _) => _ = pending.ContinueWith(t => t.Result.Dispose(), TaskContinuationOptions.OnlyOnRanToCompletion);
        _title = $"MTDesk - {name}";
        InitializeComponent();
        Title = _title;
        DeviceName.Text = name;
        InitializeOptions();
        InitializeFiles();
        InitializeDiagnostics();
        InitializeKeyboardGrab();
        InitializeGameMode();
        InitializeFrameFit();
        Loaded += async (_, _) => await AttachAsync(pending);

        // A área de rolagem marca os eventos como tratados, por isso o "true".
        Surface.AddHandler(MouseMoveEvent, new MouseEventHandler(OnMove), true);
        Surface.AddHandler(MouseDownEvent, new MouseButtonEventHandler(OnDown), true);
        Surface.AddHandler(MouseUpEvent, new MouseButtonEventHandler(OnUp), true);
        // No modo jogo o mouse fica preso à superfície, então a roda precisa ser lida nela, e não só na área de rolagem.
        Surface.PreviewMouseWheel += (_, e) =>
        {
            SendWheel(e.GetPosition(Screen), e.Delta, false);
            e.Handled = true;
        };

        SourceInitialized += (_, _) =>
        {
            _handle = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(_handle)!.AddHook(WindowMessages);
            FileDrop.Accept(_handle);
            ApplyFit();
            ComponentDispatcher.ThreadPreprocessMessage += OnKeyboard;
        };
        SizeChanged += (_, e) => ShowLabels(e.NewSize.Width >= 1320);
        Deactivated += (_, _) => ReleaseAll();
        Closed += (_, _) =>
        {
            _ended = true;
            ComponentDispatcher.ThreadPreprocessMessage -= OnKeyboard;
            if (PreviewKey is not null && !_wallpaperSaved && CurrentFrame() is { } last) Previews.Save(PreviewKey, last);
            ReleaseAll();
            StopSound();
            _sending?.Cancel();
            _clipboard?.Dispose();
            _clipboard = null;
            _connection?.Dispose();
        };
    }

    private async Task AttachAsync(Task<RemoteConnection> pending)
    {
        RemoteConnection connection;
        try
        {
            connection = await pending;
        }
        catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or InvalidDataException or ArgumentException)
        {
            if (!_ended) ConnectionFailed?.Invoke(e.Message);
            return;
        }
        // A janela foi fechada enquanto conectava.
        if (_ended)
        {
            connection.Dispose();
            return;
        }

        _connection = connection;
        _sender = new FileSender(connection);
        WaitingText.Text = Loc.T("Aguardando a tela...");
        connection.FrameReceived += OnFrame;
        connection.StatusReceived += text => Dispatcher.BeginInvoke(() => ShowBanner(text));
        ListenGame(connection);
        ListenShape(connection);
        ListenVideo(connection);
        connection.Closed += reason => Dispatcher.BeginInvoke(() =>
        {
            if (!IsLoaded) return;
            if (ConnectionLost is { } lost) lost(reason);
            else Dialog.Info(this, Loc.T("Conexão encerrada"), reason);
            Close();
        });
        ListenOptions(connection);
        ListenReceiving(connection);
        ListenDiagnostics(connection);
        connection.Start();
    }

    // Em janela estreita ou com a ampliação do Windows alta, a barra fica só com os ícones.
    private void ShowLabels(bool show)
    {
        // Sem os nomes, os botões ficam mais juntos para caber tudo na janela estreita.
        foreach (var button in Tools.Children.OfType<System.Windows.Controls.Control>())
        {
            button.Padding = show ? new Thickness(11, 6, 11, 6) : new Thickness(5, 6, 5, 6);
            button.Margin = show ? new Thickness(2, 0, 2, 0) : new Thickness(0);
        }
        void Walk(DependencyObject parent)
        {
            foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<FrameworkElement>())
            {
                if (child.Tag as string == "label") child.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                else Walk(child);
            }
        }
        Walk(Bar);
    }

    // Descomprime fora da thread da janela e só copia os pedaços prontos para a imagem na tela.
    private void OnFrame(byte[] data)
    {
        Size size;
        (Int32Rect Area, byte[] Pixels)[] pieces;
        long started = Stopwatch.GetTimestamp();
        try { (size, pieces) = Decode(data); }
        catch (Exception e) when (e is AggregateException or IOException or NotSupportedException or ArgumentException)
        {
            _connection?.Send(Msg.FrameAck);
            return;
        }

        CountFrame(data.Length, Stopwatch.GetTimestamp() - started);
        Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            if (_canvas is null || _canvas.PixelWidth != size.Width || _canvas.PixelHeight != size.Height)
            {
                _canvas = new WriteableBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Bgr32, null);
                Screen.Source = _canvas;
                Waiting.Visibility = Visibility.Collapsed;
            }
            foreach (var (area, pixels) in pieces)
                if (area.X + area.Width <= _canvas.PixelWidth && area.Y + area.Height <= _canvas.PixelHeight)
                    _canvas.WritePixels(area, pixels, area.Width * 4, 0);
            _connection?.Send(Msg.FrameAck);
        });
    }

    private static (Size, (Int32Rect, byte[])[]) Decode(byte[] data)
    {
        using var reader = new BinaryReader(new MemoryStream(data));
        var size = new Size(reader.ReadUInt16(), reader.ReadUInt16());
        var parts = new (Int32Rect Area, int Offset, int Length)[reader.ReadUInt16()];
        for (int i = 0; i < parts.Length; i++)
        {
            var area = new Int32Rect(reader.ReadUInt16(), reader.ReadUInt16(), reader.ReadUInt16(), reader.ReadUInt16());
            int length = reader.ReadInt32();
            parts[i] = (area, (int)reader.BaseStream.Position, length);
            reader.BaseStream.Seek(length, SeekOrigin.Current);
        }

        var pieces = new (Int32Rect, byte[])[parts.Length];
        Parallel.For(0, parts.Length, i =>
        {
            var (area, offset, length) = parts[i];
            using var stream = new MemoryStream(data, offset, length);
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];
            if (frame.PixelWidth != area.Width || frame.PixelHeight != area.Height)
                throw new NotSupportedException("Pedaço com tamanho errado.");
            var pixels = new byte[area.Width * area.Height * 4];
            new FormatConvertedBitmap(frame, PixelFormats.Bgr32, null, 0).CopyPixels(pixels, area.Width * 4, 0);
            pieces[i] = (area, pixels);
        });
        return (size, pieces);
    }

    // Lê as teclas direto das mensagens do Windows para ter o scan code e capturar Tab, Alt e F10.
    private void OnKeyboard(ref MSG message, ref bool handled)
    {
        if (handled || message.hwnd != _handle ||
            message.message is not (WM_KEYDOWN or WM_KEYUP or WM_SYSKEYDOWN or WM_SYSKEYUP)) return;

        long l = message.lParam.ToInt64();
        if (message.message is WM_KEYDOWN or WM_SYSKEYDOWN && message.wParam.ToInt64() == 0x47
            && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Alt))
        {
            SetGameMode(!_game);
            ReleaseAll();
            handled = true;
            return;
        }
        var key = ((ushort)message.wParam.ToInt64(), (ushort)((l >> 16) & 0xFF), (l & (1 << 24)) != 0);
        bool down = message.message is WM_KEYDOWN or WM_SYSKEYDOWN;
        // Ctrl+Print Screen tira o print deste computador, com o diagnóstico e o resto; Print Screen sozinho vai para o outro.
        if (key.Item1 == 0x2C && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            if (!down) CaptureLocalScreen();
            handled = true;
            return;
        }
        // A tecla Print Screen só avisa que foi solta; o outro computador precisa do aperto também.
        if (!down && key.Item1 == 0x2C && !_keys.Contains(key)) SendKey(key, true);
        if (down) _keys.Add(key); else _keys.Remove(key);
        SendKey(key, down);
        handled = true;
    }

    private void CaptureLocalScreen()
    {
        var area = System.Windows.Forms.SystemInformation.VirtualScreen;
        using var bitmap = new System.Drawing.Bitmap(area.Width, area.Height);
        using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
            graphics.CopyFromScreen(area.Location, System.Drawing.Point.Empty, area.Size);
        var handle = bitmap.GetHbitmap();
        try
        {
            var image = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(handle, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            System.Windows.Clipboard.SetImage(image);
            ShowBanner(Loc.T("Print deste computador copiado. Cole com Ctrl+V."));
        }
        catch (System.Runtime.InteropServices.COMException) { }
        finally { DeleteObject(handle); }
    }

    [System.Runtime.InteropServices.DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);

    private IntPtr WindowMessages(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == FileDrop.WM_DROPFILES)
        {
            ReadDrop(wParam);
            handled = true;
        }
        else if (message == WM_MOUSEHWHEEL)
        {
            SendWheel(Mouse.GetPosition(Screen), (short)(wParam.ToInt64() >> 16), true);
            handled = true;
        }
        return IntPtr.Zero;
    }

    private bool TryMap(Point point, bool clamp, out (ushort X, ushort Y) position)
    {
        position = default;
        double width = Screen.ActualWidth, height = Screen.ActualHeight;
        if (Screen.Source is null || width < 2 || height < 2) return false;
        if (!clamp && (point.X < 0 || point.Y < 0 || point.X > width || point.Y > height)) return false;
        double x = Math.Clamp(point.X / (width - 1), 0, 1);
        double y = Math.Clamp(point.Y / (height - 1), 0, 1);
        position = ((ushort)Math.Round(x * 65535), (ushort)Math.Round(y * 65535));
        return true;
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (_game)
        {
            SendGameMove();
            return;
        }
        if (!TryMap(e.GetPosition(Screen), _buttons.Count > 0, out var p) || p == _last) return;
        _last = p;
        var data = new byte[4];
        Put(data, 0, p.X);
        Put(data, 2, p.Y);
        _connection?.Send(Msg.MouseMove, data);
    }

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        if (_game)
        {
            var pressed = Convert(e.ChangedButton);
            _buttons.Add(pressed);
            SendButton(pressed, true, _last);
            return;
        }
        // Cliques na barra de rolagem ou na moldura preta ficam aqui.
        if (e.OriginalSource != Screen || !TryMap(e.GetPosition(Screen), false, out var p)) return;
        _last = p;
        var button = Convert(e.ChangedButton);
        _buttons.Add(button);
        Surface.CaptureMouse();
        SendButton(button, true, p);
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        var button = Convert(e.ChangedButton);
        if (!_buttons.Remove(button)) return;
        if (_game)
        {
            SendButton(button, false, _last);
            return;
        }
        if (TryMap(e.GetPosition(Screen), true, out var p)) _last = p;
        // Solto fora da imagem: se era um arquivo sendo arrastado, o outro PC oferece enviá-lo.
        var at = e.GetPosition(Surface);
        if (button == MouseButtons.Left && (at.X < 0 || at.Y < 0 || at.X > Surface.ActualWidth || at.Y > Surface.ActualHeight))
            RequestDragOut();
        SendButton(button, false, _last);
        if (_buttons.Count == 0) Surface.ReleaseMouseCapture();
    }

    private void ReleaseAll()
    {
        foreach (var key in _keys) SendKey(key, false);
        _keys.Clear();
        foreach (var button in _buttons) SendButton(button, false, _last);
        _buttons.Clear();
    }

    private static MouseButtons Convert(MouseButton button) => button switch
    {
        MouseButton.Left => MouseButtons.Left,
        MouseButton.Right => MouseButtons.Right,
        MouseButton.Middle => MouseButtons.Middle,
        MouseButton.XButton1 => MouseButtons.XButton1,
        _ => MouseButtons.XButton2,
    };

    private void SendKey((ushort Vk, ushort Scan, bool Extended) key, bool down)
    {
        var data = new byte[6];
        Put(data, 0, key.Vk);
        Put(data, 2, key.Scan);
        data[4] = (byte)(key.Extended ? 1 : 0);
        data[5] = (byte)(down ? 1 : 0);
        _connection?.Send(Msg.Key, data);
    }

    private void SendButton(MouseButtons button, bool down, (ushort X, ushort Y) p)
    {
        var data = new byte[9];
        BinaryPrimitives.WriteInt32LittleEndian(data, (int)button);
        data[4] = (byte)(down ? 1 : 0);
        Put(data, 5, p.X);
        Put(data, 7, p.Y);
        _connection?.Send(Msg.MouseButton, data);
    }

    private void SendWheel(Point location, int delta, bool horizontal)
    {
        if (!TryMap(location, false, out var p)) return;
        var data = new byte[7];
        BinaryPrimitives.WriteInt16LittleEndian(data, (short)delta);
        data[2] = (byte)(horizontal ? 1 : 0);
        Put(data, 3, p.X);
        Put(data, 5, p.Y);
        _connection?.Send(Msg.MouseWheel, data);
    }

    private static void Put(byte[] data, int offset, ushort value) =>
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), value);
}
