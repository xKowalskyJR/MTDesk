using System.Runtime.InteropServices;
using System.Windows.Input;

namespace MTDesk.Ui;

// Modo jogo: o mouse deixa de mandar a posição e passa a mandar só o quanto se mexeu.
// Os jogos recolocam o cursor no meio da tela a cada quadro, então a posição absoluta faz a câmera girar sem parar.
public partial class RemoteWindow
{
    private bool _game;

    private void InitializeGameMode()
    {
        GameButton.Click += (_, _) => SetGameMode(GameButton.IsChecked == true);
        Deactivated += (_, _) => SetGameMode(false);
        Closed += (_, _) => SetGameMode(false);
    }

    private void SetGameMode(bool on)
    {
        if (on == _game) return;
        if (on && (_connection is null || Surface.ActualWidth < 2)) { GameButton.IsChecked = false; return; }
        _game = on;
        GameButton.IsChecked = on;
        foreach (var button in _buttons) SendButton(button, false, _last);
        _buttons.Clear();
        _connection?.Send(Msg.MouseMode, [(byte)(on ? 1 : 0)]);
        if (on)
        {
            Surface.Cursor = Cursors.None;
            Surface.CaptureMouse();
            Confine();
            Recenter();
            ShowTransfer(Loc.T("Modo jogo ligado. Ctrl+Alt+G para sair."), 100, "");
        }
        else
        {
            Surface.Cursor = null;
            Surface.ReleaseMouseCapture();
            ClipCursor(IntPtr.Zero);
        }
    }

    private (int X, int Y, int Width, int Height) SurfaceBounds()
    {
        var origin = Surface.PointToScreen(new System.Windows.Point(0, 0));
        var corner = Surface.PointToScreen(new System.Windows.Point(Surface.ActualWidth, Surface.ActualHeight));
        return ((int)origin.X, (int)origin.Y, (int)(corner.X - origin.X), (int)(corner.Y - origin.Y));
    }

    private void Confine()
    {
        var (x, y, w, h) = SurfaceBounds();
        var area = new Rect { Left = x, Top = y, Right = x + w, Bottom = y + h };
        ClipCursor(ref area);
    }

    private void Recenter()
    {
        var (x, y, w, h) = SurfaceBounds();
        SetCursorPos(x + w / 2, y + h / 2);
    }

    private void SendGameMove()
    {
        var (x, y, w, h) = SurfaceBounds();
        int centerX = x + w / 2, centerY = y + h / 2;
        if (!GetCursorPos(out var now)) return;
        int dx = now.X - centerX, dy = now.Y - centerY;
        if (dx == 0 && dy == 0) return;
        SetCursorPos(centerX, centerY);
        var data = new byte[4];
        BitConverter.TryWriteBytes(data.AsSpan(0), (short)Math.Clamp(dx, short.MinValue, short.MaxValue));
        BitConverter.TryWriteBytes(data.AsSpan(2), (short)Math.Clamp(dy, short.MinValue, short.MaxValue));
        _connection?.Send(Msg.MouseDelta, data);
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }

    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern bool ClipCursor(ref Rect area);
    [DllImport("user32.dll")] private static extern bool ClipCursor(IntPtr area);
}
