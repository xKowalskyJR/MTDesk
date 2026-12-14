using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace MTDesk.Ui;

public static class WindowTheme
{
    public static void DarkTitleBar(Window window) =>
        window.SourceInitialized += (_, _) =>
        {
            int enabled = 1;
            var handle = new WindowInteropHelper(window).Handle;
            DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int));

            // Sem isto a barra de título usa a cor de destaque do Windows.
            int caption = 0x00181311;
            DwmSetWindowAttribute(handle, 35, ref caption, sizeof(int));
        };

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
