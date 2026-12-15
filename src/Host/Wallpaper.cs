using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace MTDesk.Host;

// O papel de parede deste computador, reduzido, para quem controla mostrar no cartão dele.
public static class Wallpaper
{
    private const int Width = 640;

    public static byte[]? Load()
    {
        try
        {
            var path = CurrentPath();
            if (path is null) return null;
            using var original = Image.FromFile(path);
            int width = Math.Min(Width, original.Width), height = Math.Max(1, original.Height * width / original.Width);
            using var small = new Bitmap(width, height);
            using (var graphics = Graphics.FromImage(small))
            {
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.DrawImage(original, 0, 0, width, height);
            }
            using var stream = new MemoryStream();
            small.Save(stream, ImageFormat.Jpeg);
            return stream.ToArray();
        }
        catch (Exception e) when (e is IOException or OutOfMemoryException or ArgumentException or ExternalException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? CurrentPath()
    {
        var path = new StringBuilder(520);
        if (SystemParametersInfo(0x73, path.Capacity, path, 0) && File.Exists(path.ToString())) return path.ToString();
        var cached = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Windows", "Themes", "TranscodedWallpaper");
        return File.Exists(cached) ? cached : null;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(int action, int parameter, StringBuilder value, int flags);
}
