using System.Buffers.Binary;

namespace MTDesk.Client;

public sealed class RemoteForm : Form
{
    private readonly RemoteConnection _connection;
    private readonly RemoteView _view;
    private readonly string _title;

    public RemoteForm(RemoteConnection connection, string host)
    {
        _connection = connection;
        _title = $"MTDesk - {host}";
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = _title;
        Icon = AppIcon.Value;
        ClientSize = new Size(1280, 720);
        StartPosition = FormStartPosition.CenterScreen;
        WindowState = FormWindowState.Maximized;

        _view = new RemoteView(connection) { Dock = DockStyle.Fill };
        Controls.Add(_view);

        connection.FrameReceived += OnFrame;
        connection.StatusReceived += text => Post(() => Text = $"{_title} - {text}");
        connection.Closed += reason => Post(() =>
        {
            MessageBox.Show(this, reason, "MTDesk", MessageBoxButtons.OK, MessageBoxIcon.Information);
            Close();
        });
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _view.Focus();
        _connection.Start();
    }

    protected override void OnDeactivate(EventArgs e)
    {
        _view.ReleaseAll();
        base.OnDeactivate(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _view.ReleaseAll();
        _connection.Dispose();
        base.OnFormClosed(e);
    }

    private void OnFrame(byte[] data)
    {
        Bitmap image;
        try
        {
            using var stream = new MemoryStream(data, 8, data.Length - 8);
            using var decoded = Image.FromStream(stream);
            image = new Bitmap(decoded);
        }
        catch (ArgumentException) { _connection.Send(Msg.FrameAck); return; }

        Post(() =>
        {
            Text = _title;
        Icon = AppIcon.Value;
            _view.SetImage(image);
            _connection.Send(Msg.FrameAck);
        });
    }

    private void Post(Action action)
    {
        try
        {
            if (IsHandleCreated && !IsDisposed) BeginInvoke(action);
        }
        catch (InvalidOperationException) { }
    }
}

public sealed class RemoteView : Control
{
    private const int WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
    private const int WM_MOUSEHWHEEL = 0x20E;

    private readonly RemoteConnection _connection;
    private readonly HashSet<(ushort Vk, ushort Scan, bool Extended)> _keys = new();
    private readonly HashSet<MouseButtons> _buttons = new();
    private Bitmap? _image;
    private (ushort X, ushort Y) _last;

    public RemoteView(RemoteConnection connection)
    {
        _connection = connection;
        SetStyle(ControlStyles.Selectable | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Color.Black;
        TabStop = true;
    }

    public void SetImage(Bitmap image)
    {
        _image?.Dispose();
        _image = image;
        Invalidate();
    }

    public void ReleaseAll()
    {
        foreach (var key in _keys) SendKey(key, false);
        _keys.Clear();
        foreach (var button in _buttons) SendButton(button, false, _last);
        _buttons.Clear();
    }

    private Rectangle ImageArea()
    {
        if (_image is null) return Rectangle.Empty;
        double scale = Math.Min((double)Width / _image.Width, (double)Height / _image.Height);
        int w = (int)(_image.Width * scale), h = (int)(_image.Height * scale);
        return new Rectangle((Width - w) / 2, (Height - h) / 2, w, h);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        var area = ImageArea();
        if (area.Width <= 0 || area.Height <= 0)
        {
            TextRenderer.DrawText(e.Graphics, "Aguardando a tela...", Font, ClientRectangle, Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        e.Graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
        e.Graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
        e.Graphics.DrawImage(_image!, area);
    }

    private bool TryMap(Point p, bool clamp, out (ushort X, ushort Y) position)
    {
        position = default;
        var area = ImageArea();
        if (area.Width < 2 || area.Height < 2 || (!clamp && !area.Contains(p))) return false;
        double x = Math.Clamp((double)(p.X - area.X) / (area.Width - 1), 0, 1);
        double y = Math.Clamp((double)(p.Y - area.Y) / (area.Height - 1), 0, 1);
        position = ((ushort)Math.Round(x * 65535), (ushort)Math.Round(y * 65535));
        return true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!TryMap(e.Location, _buttons.Count > 0, out var p) || p == _last) return;
        _last = p;
        var data = new byte[4];
        Put(data, 0, p.X);
        Put(data, 2, p.Y);
        _connection.Send(Msg.MouseMove, data);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        Focus();
        if (!TryMap(e.Location, false, out var p)) return;
        _last = p;
        _buttons.Add(e.Button);
        SendButton(e.Button, true, p);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (!_buttons.Remove(e.Button)) return;
        if (TryMap(e.Location, true, out var p)) _last = p;
        SendButton(e.Button, false, _last);
    }

    protected override void OnMouseWheel(MouseEventArgs e) => SendWheel(e.Location, e.Delta, false);

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_MOUSEHWHEEL)
        {
            long w = m.WParam.ToInt64(), l = m.LParam.ToInt64();
            var screen = new Point((short)l, (short)(l >> 16));
            SendWheel(PointToClient(screen), (short)(w >> 16), true);
            return;
        }
        base.WndProc(ref m);
    }

    public override bool PreProcessMessage(ref Message m)
    {
        if (m.Msg is not (WM_KEYDOWN or WM_KEYUP or WM_SYSKEYDOWN or WM_SYSKEYUP))
            return base.PreProcessMessage(ref m);

        long l = m.LParam.ToInt64();
        var key = ((ushort)m.WParam.ToInt64(), (ushort)((l >> 16) & 0xFF), (l & (1 << 24)) != 0);
        bool down = m.Msg is WM_KEYDOWN or WM_SYSKEYDOWN;
        if (down) _keys.Add(key); else _keys.Remove(key);
        SendKey(key, down);
        return true;
    }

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

    protected override void Dispose(bool disposing)
    {
        if (disposing) _image?.Dispose();
        base.Dispose(disposing);
    }
}
