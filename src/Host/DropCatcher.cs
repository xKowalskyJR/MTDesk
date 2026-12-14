using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace MTDesk.Host;

// Quando quem controla solta o mouse fora da tela remota, uma janela quase invisível aparece sob o
// cursor. Se havia arquivos sendo arrastados, o Windows os entrega a ela.
internal static class DropCatcher
{
    // Precisa ser chamado na thread das janelas.
    public static void Catch(Action<string[]> dropped)
    {
        var window = new Window
        {
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            AllowsTransparency = true,
            Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
            Width = 64,
            Height = 64,
            Left = -200,
            Top = -200,
        };
        window.SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(window).Handle;
            FileDrop.Accept(handle);
            HwndSource.FromHwnd(handle)!.AddHook((IntPtr _, int message, IntPtr wParam, IntPtr _, ref bool handled) =>
            {
                if (message != FileDrop.WM_DROPFILES) return IntPtr.Zero;
                handled = true;
                var paths = FileDrop.Read(wParam);
                window.Dispatcher.BeginInvoke(window.Close);
                dropped(paths);
                return IntPtr.Zero;
            });
        };
        window.Show();
        if (GetCursorPos(out var cursor))
            SetWindowPos(new WindowInteropHelper(window).Handle, -1, cursor.X - 40, cursor.Y - 40, 80, 80, 0x0010);

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            window.Close();
        };
        timer.Start();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, int flags);
}
