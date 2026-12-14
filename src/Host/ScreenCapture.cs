using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Drawing2D;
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
    private Bitmap? _scaled;
    private int _quality;

    // Monitores deste PC, um por linha, com * no principal.
    public static string List() => string.Join('\n',
        Screen.AllScreens.Select(s => $"{s.Bounds.Width}x{s.Bounds.Height}{(s.Primary ? "*" : "")}"));

    public static Rectangle BoundsOf(byte screen)
    {
        var all = Screen.AllScreens;
        return screen < all.Length ? all[screen].Bounds : Screen.PrimaryScreen!.Bounds;
    }

    public byte[] Capture(StreamOptions options)
    {
        var bounds = BoundsOf(options.Screen);
        var bitmap = Sized(ref _bitmap, bounds.Size);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
            if (options.RemoteCursor) DrawCursor(g, bounds.Location);
        }

        if (options.Scale < 100)
        {
            var size = new Size(bounds.Width * options.Scale / 100, bounds.Height * options.Scale / 100);
            var scaled = Sized(ref _scaled, size);
            using var g = Graphics.FromImage(scaled);
            g.InterpolationMode = InterpolationMode.Bilinear;
            g.DrawImage(bitmap, new Rectangle(Point.Empty, size));
            bitmap = scaled;
        }

        if (_quality != options.Quality)
        {
            _quality = options.Quality;
            _parameters.Param[0]?.Dispose();
            _parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)_quality);
        }

        _stream.SetLength(0);
        Span<byte> header = stackalloc byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(header, bounds.Width);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], bounds.Height);
        _stream.Write(header);
        bitmap.Save(_stream, _jpeg, _parameters);
        return _stream.ToArray();
    }

    private static Bitmap Sized(ref Bitmap? bitmap, Size size)
    {
        if (bitmap is null || bitmap.Size != size)
        {
            bitmap?.Dispose();
            bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format24bppRgb);
        }
        return bitmap;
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
        _scaled?.Dispose();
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
