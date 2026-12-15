using System.Runtime.InteropServices;
using MTDesk.Client;
using System.Windows.Input;

namespace MTDesk.Ui;

// Modo jogo: o mouse deixa de mandar a posiÃ§Ã£o e passa a mandar sÃ³ o quanto se mexeu.
// Os jogos recolocam o cursor no meio da tela a cada quadro, entÃ£o a posiÃ§Ã£o absoluta faz a cÃ¢mera girar sem parar.
public partial class RemoteWindow
{
    private bool _game;
    // O computador remoto estÃ¡ com o cursor escondido (jogo). Quem sai do modo Ã  mÃ£o sÃ³ volta quando o cursor reaparecer.
    private bool _hostHidden, _declined;
    private System.Windows.Input.Cursor? _shape;

    private static readonly System.Windows.Input.Cursor[] Shapes =
    [
        Cursors.Arrow, Cursors.IBeam, Cursors.Wait, Cursors.Cross, Cursors.UpArrow, Cursors.SizeNWSE, Cursors.SizeNESW,
        Cursors.SizeWE, Cursors.SizeNS, Cursors.SizeAll, Cursors.No, Cursors.Hand, Cursors.AppStarting, Cursors.Help,
    ];

    private void ListenShape(RemoteConnection connection) => connection.CursorShapeReceived += index => Dispatcher.BeginInvoke(() =>
    {
        if (index >= Shapes.Length) return;
        _shape = Shapes[index];
        if (!_game) Surface.Cursor = _shape;
    });

    private void ListenGame(RemoteConnection connection) => connection.GameCursorReceived += hidden => Dispatcher.BeginInvoke(() =>
    {
        _hostHidden = hidden;
        if (!hidden) _declined = false;
        SetGameMode(hidden && !_declined && IsActive, true);
    });

    private void InitializeGameMode()
    {
        Deactivated += (_, _) => SetGameMode(false, true);
        Activated += (_, _) => { if (_hostHidden && !_declined) SetGameMode(true, true); };
        Closed += (_, _) => SetGameMode(false, true);
        // Rede de segurança: se a janela deixar de ser a ativa por qualquer motivo, o mouse volta.
        var guard = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        guard.Tick += (_, _) => { if (_game && !IsActive) SetGameMode(false, true); };
        guard.Start();
    }

    private void SetGameMode(bool on, bool automatic = false)
    {
        if (on == _game) return;
        if (!on && !automatic) _declined = true;
        if (on && !automatic) _declined = false;
        if (on && (_connection is null || Surface.ActualWidth < 2)) return;
        _game = on;
        foreach (var button in _buttons) SendButton(button, false, _last);
        _buttons.Clear();
        _connection?.Send(Msg.MouseMode, [(byte)(on ? 1 : 0)]);
        if (on)
        {
            Surface.Cursor = Cursors.None;
            Surface.CaptureMouse();
            Confine();
            ListenRaw(true);
            ShowTransfer(GameToast, 100, "");
            HideTransferLater(3000);
        }
        else
        {
            Surface.Cursor = _shape;
            Surface.ReleaseMouseCapture();
            ClipCursor(IntPtr.Zero);
            ListenRaw(false);
            if (TransferTitle.Text == GameToast) Transfer.Visibility = System.Windows.Visibility.Collapsed;
        }
    }

    private (int X, int Y, int Width, int Height) SurfaceBounds()
    {
        var origin = Surface.PointToScreen(new System.Windows.Point(0, 0));
        var corner = Surface.PointToScreen(new System.Windows.Point(Surface.ActualWidth, Surface.ActualHeight));
        return ((int)origin.X, (int)origin.Y, (int)(corner.X - origin.X), (int)(corner.Y - origin.Y));
    }

    private string GameToast => Loc.T("Modo jogo ligado. Ctrl+Alt+G para sair.");

    // O cursor fica preso no meio da imagem; quem manda o movimento é o mouse "cru" (WM_INPUT), sem recolocar o cursor a cada passo.
    private void Confine()
    {
        var (x, y, w, h) = SurfaceBounds();
        int cx = x + w / 2, cy = y + h / 2;
        var area = new Rect { Left = cx, Top = cy, Right = cx + 2, Bottom = cy + 2 };
        ClipCursor(ref area);
    }

    private void ListenRaw(bool on)
    {
        var device = new RawDevice { UsagePage = 1, Usage = 2, Flags = on ? 0u : 1u, Target = on ? _handle : IntPtr.Zero };
        RegisterRawInputDevices([device], 1, (uint)Marshal.SizeOf<RawDevice>());
    }

    // Soma o movimento relativo do mouse que chegou na mensagem.
    private void ReadRaw(IntPtr rawInput)
    {
        uint size = 0;
        uint header = (uint)Marshal.SizeOf<RawHeader>();
        GetRawInputData(rawInput, 0x10000003, IntPtr.Zero, ref size, header);
        if (size == 0 || size > 1024) return;
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (GetRawInputData(rawInput, 0x10000003, buffer, ref size, header) != size) return;
            if (Marshal.ReadInt32(buffer, 0) != 0) return; // só mouse
            int flags = Marshal.ReadInt16(buffer, (int)header);
            if ((flags & 1) != 0) return; // posição absoluta: não é movimento
            int dx = Marshal.ReadInt32(buffer, (int)header + 12), dy = Marshal.ReadInt32(buffer, (int)header + 16);
            if (dx == 0 && dy == 0) return;
            var data = new byte[4];
            BitConverter.TryWriteBytes(data.AsSpan(0), (short)Math.Clamp(dx, short.MinValue, short.MaxValue));
            BitConverter.TryWriteBytes(data.AsSpan(2), (short)Math.Clamp(dy, short.MinValue, short.MaxValue));
            _connection?.Send(Msg.MouseDelta, data);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct RawDevice { public ushort UsagePage, Usage; public uint Flags; public IntPtr Target; }
    [StructLayout(LayoutKind.Sequential)] private struct RawHeader { public uint Type, Size; public IntPtr Device, Parameter; }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterRawInputDevices(RawDevice[] devices, uint count, uint size);
    [DllImport("user32.dll")] private static extern uint GetRawInputData(IntPtr rawInput, uint command, IntPtr data, ref uint size, uint header);
    [DllImport("user32.dll")] private static extern bool ClipCursor(ref Rect area);
    [DllImport("user32.dll")] private static extern bool ClipCursor(IntPtr area);
}
