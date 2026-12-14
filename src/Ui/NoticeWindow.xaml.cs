using System.Net;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace MTDesk.Ui;

public partial class NoticeWindow : Window
{
    private const int ExtendedStyle = -20;

    public NoticeWindow(IPAddress address, Action disconnect)
    {
        InitializeComponent();
        Message.Text = $"● Este PC está sendo controlado por {address}";
        DisconnectButton.Click += (_, _) => disconnect();
        SizeChanged += (_, _) =>
        {
            Left = SystemParameters.WorkArea.Right - ActualWidth - 12;
            Top = SystemParameters.WorkArea.Bottom - ActualHeight - 12;
        };
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            SetWindowLong(handle, ExtendedStyle, GetWindowLong(handle, ExtendedStyle) | 0x08000000 | 0x00000080);
        };
    }

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr window, int index, int value);
}
