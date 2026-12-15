using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace MTDesk.Ui;

// Maximizada, uma janela sem moldura passa um pouco da borda do monitor.
// Em vez de adivinhar quanto, mede o que passou e recua o conteúdo exatamente isso.
public partial class RemoteWindow
{
    private void InitializeFrameFit()
    {
        StateChanged += (_, _) => Dispatcher.BeginInvoke(FitMaximized);
        SizeChanged += (_, _) => FitMaximized();
        LocationChanged += (_, _) => FitMaximized();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(FitMaximized);
        SourceInitialized += (_, _) => Dispatcher.BeginInvoke(FitMaximized);
    }

    private void FitMaximized()
    {
        if (Content is not FrameworkElement root) return;
        var handle = new WindowInteropHelper(this).Handle;
        if (WindowState != WindowState.Maximized || handle == IntPtr.Zero)
        {
            if (root.Margin != default) root.Margin = default;
            return;
        }
        var info = new WorkArea { Size = Marshal.SizeOf<WorkArea>() };
        if (!GetWindowRect(handle, out var window) || !GetMonitorInfo(MonitorFromWindow(handle, 2), ref info)) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        // Em tela cheia a janela cobre até a barra de tarefas; fora dela, só a área de trabalho.
        bool full = WindowStyle == WindowStyle.None;
        int left = full ? info.MonitorLeft : info.Left, top = full ? info.MonitorTop : info.Top;
        int right = full ? info.MonitorRight : info.Right, bottom = full ? info.MonitorBottom : info.Bottom;
        var margin = new Thickness(
            Math.Max(0, left - window.Left) / dpi.DpiScaleX,
            Math.Max(0, top - window.Top) / dpi.DpiScaleY,
            Math.Max(0, window.Right - right) / dpi.DpiScaleX,
            Math.Max(0, window.Bottom - bottom) / dpi.DpiScaleY);
        if (root.Margin != margin) root.Margin = margin;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WorkArea { public int Size, MonitorLeft, MonitorTop, MonitorRight, MonitorBottom, Left, Top, Right, Bottom, Flags; }

    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref WorkArea info);
}
