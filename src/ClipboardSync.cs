using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Interop;
using System.Windows.Threading;
using Clipboard = System.Windows.Forms.Clipboard;
using DataObject = System.Windows.Forms.DataObject;
using Image = System.Drawing.Image;
using ImageFormat = System.Drawing.Imaging.ImageFormat;

namespace MTDesk;

// Área de transferência compartilhada: texto e imagem.
// Formato: 1 byte com o tipo, seguido do texto em UTF-8 ou da imagem em PNG.
public sealed class ClipboardSync : IDisposable
{
    private const byte TextKind = 0, ImageKind = 1;
    private const int WM_CLIPBOARDUPDATE = 0x31D;

    private readonly Dispatcher _dispatcher;
    private readonly Action<byte[]> _changed;
    private readonly DispatcherTimer _settle;
    private HwndSource? _window;
    private byte[] _last = [];
    private uint _ignored;
    private volatile bool _disposed;

    public ClipboardSync(Dispatcher dispatcher, Action<byte[]> changed)
    {
        _dispatcher = dispatcher;
        _changed = changed;
        // Alguns programas gravam várias vezes seguidas; só a última interessa.
        _settle = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(150) };
        _settle.Stop();
        _settle.Tick += (_, _) =>
        {
            _settle.Stop();
            Publish();
        };
        dispatcher.BeginInvoke(Listen);
    }

    public void Set(byte[] data) => _dispatcher.BeginInvoke(() =>
    {
        if (_disposed || data.Length < 1) return;
        try
        {
            var content = new DataObject();
            if (data[0] == TextKind)
            {
                content.SetText(Encoding.UTF8.GetString(data, 1, data.Length - 1));
                Clipboard.SetDataObject(content, true, 5, 100);
            }
            else if (data[0] == ImageKind)
            {
                using var stream = new MemoryStream(data, 1, data.Length - 1);
                using var image = Image.FromStream(stream);
                content.SetImage(image);
                Clipboard.SetDataObject(content, true, 5, 100);
            }
            else return;
            _last = SHA256.HashData(data);
            _ignored = GetClipboardSequenceNumber();
        }
        catch (Exception e) when (e is ExternalException or ArgumentException or OutOfMemoryException)
        {
            Log.Write($"área de transferência: {e.Message}");
        }
    });

    public void Dispose()
    {
        _disposed = true;
        _dispatcher.BeginInvoke(() =>
        {
            _settle.Stop();
            if (_window is null) return;
            RemoveClipboardFormatListener(_window.Handle);
            _window.Dispose();
            _window = null;
        });
    }

    private void Listen()
    {
        if (_disposed) return;
        var parameters = new HwndSourceParameters("MTDesk área de transferência")
        {
            ParentWindow = new IntPtr(-3), // janela só de mensagens
            WindowStyle = 0,
        };
        _window = new HwndSource(parameters);
        _window.AddHook((IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled) =>
        {
            if (message == WM_CLIPBOARDUPDATE)
            {
                _settle.Stop();
                _settle.Start();
            }
            return IntPtr.Zero;
        });
        _ignored = GetClipboardSequenceNumber();
        AddClipboardFormatListener(_window.Handle);
    }

    private void Publish()
    {
        if (_disposed || GetClipboardSequenceNumber() == _ignored) return;
        try
        {
            var content = Clipboard.GetDataObject();
            // Gerenciadores de senha marcam o que não deve ser copiado para outros lugares.
            if (content is null || content.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing")
                || content.GetDataPresent("Clipboard Viewer Ignore")) return;

            byte[] data;
            if (Clipboard.ContainsText())
                data = [TextKind, .. Encoding.UTF8.GetBytes(Clipboard.GetText())];
            else if (Clipboard.ContainsImage())
            {
                using var image = Clipboard.GetImage();
                if (image is null) return;
                using var stream = new MemoryStream();
                stream.WriteByte(ImageKind);
                image.Save(stream, ImageFormat.Png);
                data = stream.ToArray();
            }
            else return;

            if (data.Length <= 1 || data.Length > Protocol.MaxClipboard) return;
            var hash = SHA256.HashData(data);
            if (hash.AsSpan().SequenceEqual(_last)) return;
            _last = hash;
            _changed(data);
        }
        catch (Exception e) when (e is ExternalException or ArgumentException or OutOfMemoryException)
        {
            Log.Write($"área de transferência: {e.Message}");
        }
    }

    [DllImport("user32.dll")] private static extern bool AddClipboardFormatListener(IntPtr window);
    [DllImport("user32.dll")] private static extern bool RemoveClipboardFormatListener(IntPtr window);
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
}
