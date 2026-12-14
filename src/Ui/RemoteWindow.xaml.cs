using System.Buffers.Binary;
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

    private readonly RemoteConnection _connection;
    private readonly string _title;
    private readonly HashSet<(ushort Vk, ushort Scan, bool Extended)> _keys = new();
    private readonly HashSet<MouseButtons> _buttons = new();
    private (ushort X, ushort Y) _last;
    private IntPtr _handle;
    private WriteableBitmap? _canvas;

    public RemoteWindow(RemoteConnection connection, string name)
    {
        _connection = connection;
        _title = $"MTDesk - {name}";
        InitializeComponent();
        WindowTheme.DarkTitleBar(this);
        Title = _title;
        DeviceName.Text = name;
        InitializeOptions();

        connection.FrameReceived += OnFrame;
        connection.PrivacyReceived += state => Dispatcher.BeginInvoke(() => ShowPrivacy(state));
        connection.StatusReceived += text => Dispatcher.BeginInvoke(() => Title = $"{_title} - {text}");
        connection.Closed += reason => Dispatcher.BeginInvoke(() =>
        {
            if (!IsLoaded) return;
            Dialog.Info(this, "Conexão encerrada", reason);
            Close();
        });

        Surface.MouseMove += OnMove;
        Surface.MouseDown += OnDown;
        Surface.MouseUp += OnUp;
        Surface.MouseWheel += (_, e) => SendWheel(e.GetPosition(Screen), e.Delta, false);

        SourceInitialized += (_, _) =>
        {
            _handle = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(_handle)!.AddHook(HorizontalWheel);
            ComponentDispatcher.ThreadPreprocessMessage += OnKeyboard;
        };
        ContentRendered += (_, _) => _connection.Start();
        Deactivated += (_, _) => ReleaseAll();
        Closed += (_, _) =>
        {
            ComponentDispatcher.ThreadPreprocessMessage -= OnKeyboard;
            ReleaseAll();
            StopSound();
            _connection.Dispose();
        };
    }

    // Descomprime fora da thread da janela e só copia os pedaços prontos para a imagem na tela.
    private void ShowPrivacy(PrivacyState state)
    {
        PrivacyText.Text = state switch
        {
            PrivacyState.Active => "● Tela preta ativa",
            PrivacyState.Failed => "● Tela preta inativa",
            _ => "Tela preta desligada",
        };
        PrivacyText.Foreground = state switch
        {
            PrivacyState.Active => Brushes.LightGreen,
            PrivacyState.Failed => Brushes.OrangeRed,
            _ => Brushes.Gray,
        };
        if (state == PrivacyState.Failed)
            Dialog.Warn(this, "Tela preta inativa",
                "A tela do computador remoto está visível para quem estiver diante dele.");
    }

    private void OnFrame(byte[] data)
    {
        Size size;
        (Int32Rect Area, byte[] Pixels)[] pieces;
        try { (size, pieces) = Decode(data); }
        catch (Exception e) when (e is AggregateException or IOException or NotSupportedException or ArgumentException)
        {
            _connection.Send(Msg.FrameAck);
            return;
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            Title = _title;
            if (_canvas is null || _canvas.PixelWidth != size.Width || _canvas.PixelHeight != size.Height)
            {
                _canvas = new WriteableBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Bgr32, null);
                Screen.Source = _canvas;
                Waiting.Visibility = Visibility.Collapsed;
            }
            foreach (var (area, pixels) in pieces)
                if (area.X + area.Width <= _canvas.PixelWidth && area.Y + area.Height <= _canvas.PixelHeight)
                    _canvas.WritePixels(area, pixels, area.Width * 4, 0);
            _connection.Send(Msg.FrameAck);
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
        var key = ((ushort)message.wParam.ToInt64(), (ushort)((l >> 16) & 0xFF), (l & (1 << 24)) != 0);
        bool down = message.message is WM_KEYDOWN or WM_SYSKEYDOWN;
        if (down) _keys.Add(key); else _keys.Remove(key);
        SendKey(key, down);
        handled = true;
    }

    private IntPtr HorizontalWheel(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WM_MOUSEHWHEEL)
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
        if (!TryMap(e.GetPosition(Screen), _buttons.Count > 0, out var p) || p == _last) return;
        _last = p;
        var data = new byte[4];
        Put(data, 0, p.X);
        Put(data, 2, p.Y);
        _connection.Send(Msg.MouseMove, data);
    }

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        if (!TryMap(e.GetPosition(Screen), false, out var p)) return;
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
        if (TryMap(e.GetPosition(Screen), true, out var p)) _last = p;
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
        _connection.Send(Msg.Key, data);
    }

    private void SendButton(MouseButtons button, bool down, (ushort X, ushort Y) p)
    {
        var data = new byte[9];
        BinaryPrimitives.WriteInt32LittleEndian(data, (int)button);
        data[4] = (byte)(down ? 1 : 0);
        Put(data, 5, p.X);
        Put(data, 7, p.Y);
        _connection.Send(Msg.MouseButton, data);
    }

    private void SendWheel(Point location, int delta, bool horizontal)
    {
        if (!TryMap(location, false, out var p)) return;
        var data = new byte[7];
        BinaryPrimitives.WriteInt16LittleEndian(data, (short)delta);
        data[2] = (byte)(horizontal ? 1 : 0);
        Put(data, 3, p.X);
        Put(data, 5, p.Y);
        _connection.Send(Msg.MouseWheel, data);
    }

    private static void Put(byte[] data, int offset, ushort value) =>
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), value);
}
