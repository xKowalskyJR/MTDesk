using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MTDesk.Host;

public sealed class ScreenCapture : IDisposable
{
    private readonly ImageCodecInfo _jpeg = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
    private readonly EncoderParameters _parameters = new(1);
    private readonly MemoryStream _stream = new();
    private Bitmap? _bitmap;

    public ScreenCapture(long quality = 65) =>
        _parameters.Param[0] = new EncoderParameter(Encoder.Quality, quality);

    public byte[] Capture()
    {
        var bounds = Screen.PrimaryScreen!.Bounds;
        if (_bitmap is null || _bitmap.Size != bounds.Size)
        {
            _bitmap?.Dispose();
            _bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
        }

        using (var g = Graphics.FromImage(_bitmap))
        {
            g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
            DrawCursor(g, bounds.Location);
        }

        _stream.SetLength(0);
        Span<byte> size = stackalloc byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(size, bounds.Width);
        BinaryPrimitives.WriteInt32LittleEndian(size[4..], bounds.Height);
        _stream.Write(size);
        _bitmap.Save(_stream, _jpeg, _parameters);
        return _stream.ToArray();
    }

    private static void DrawCursor(Graphics g, Point origin)
    {
        var info = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref info) || (info.flags & 1) == 0) return;
        if (!GetIconInfo(info.hCursor, out var icon)) return;

        var hdc = g.GetHdc();
        try
        {
            DrawIconEx(hdc, info.x - origin.X - icon.xHotspot, info.y - origin.Y - icon.yHotspot,
                info.hCursor, 0, 0, 0, IntPtr.Zero, 3);
        }
        finally
        {
            g.ReleaseHdc(hdc);
            if (icon.hbmMask != IntPtr.Zero) DeleteObject(icon.hbmMask);
            if (icon.hbmColor != IntPtr.Zero) DeleteObject(icon.hbmColor);
        }
    }

    public void Dispose()
    {
        _bitmap?.Dispose();
        _parameters.Dispose();
        _stream.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO { public int cbSize; public int flags; public IntPtr hCursor; public int x; public int y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO { public int fIcon; public int xHotspot; public int yHotspot; public IntPtr hbmMask; public IntPtr hbmColor; }

    [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CURSORINFO info);
    [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr icon, out ICONINFO info);
    [DllImport("user32.dll")] private static extern bool DrawIconEx(IntPtr hdc, int x, int y, IntPtr icon, int width, int height, int step, IntPtr brush, int flags);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
}
