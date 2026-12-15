using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MTDesk;

// Última imagem vista de cada computador, para o cartão dele. Fica cifrada como as senhas.
public static class Previews
{
    private const double Width = 480;

    private static string PathOf(string address) => Path.Combine(Storage.Folder, "previas",
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(address.ToLowerInvariant()))[..12]));

    public static void Save(string address, BitmapSource screen)
    {
        try
        {
            double scale = Math.Min(1, Width / screen.PixelWidth);
            var encoder = new JpegBitmapEncoder { QualityLevel = 80 };
            encoder.Frames.Add(BitmapFrame.Create(new TransformedBitmap(screen, new ScaleTransform(scale, scale))));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            var path = PathOf(address);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, ProtectedData.Protect(stream.ToArray(), null, DataProtectionScope.CurrentUser));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException
            or NotSupportedException or ArgumentException)
        {
            Log.Write($"prévia não salva: {e.Message}");
        }
    }

    // Imagem já pronta em JPEG, como o papel de parede que o outro computador manda.
    public static void SaveJpeg(string address, byte[] jpeg)
    {
        try
        {
            var path = PathOf(address);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, ProtectedData.Protect(jpeg, null, DataProtectionScope.CurrentUser));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        {
            Log.Write($"prévia não salva: {e.Message}");
        }
    }

    public static ImageSource? Load(string address)
    {
        try
        {
            var path = PathOf(address);
            if (!File.Exists(path)) return null;
            var data = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = new MemoryStream(data);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or NotSupportedException)
        {
            return null;
        }
    }

    public static void Delete(string address)
    {
        try { File.Delete(PathOf(address)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DirectoryNotFoundException) { }
    }
}
