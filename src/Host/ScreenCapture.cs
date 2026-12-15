using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MTDesk.Host;

public sealed class ScreenCapture : IDisposable
{
    // Múltiplo do bloco do JPEG, para os pedaços não deixarem emenda.
    private const int Tile = 64;
    // Áreas grandes são divididas em faixas para comprimir em vários núcleos.
    private const int MaxStripHeight = 4 * Tile;

    private readonly ImageCodecInfo _jpeg = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
    private Bitmap? _bitmap;
    private Bitmap? _scaled;
    private byte[] _current = [];
    private byte[] _previous = [];
    private Size _size;
    private StreamOptions? _sent;
    private DesktopDuplication? _duplication;
    private long _retryDuplication;
    private (int Flags, IntPtr Shape, int X, int Y) _cursor;

    // Qual forma de captura está em uso, para o log.
    public string Method => _duplication is null ? "GDI" : "DXGI";

    // Monitores deste PC, um por linha, com * no principal.
    public static string List() => string.Join('\n',
        Screen.AllScreens.Select(s => $"{s.Bounds.Width}x{s.Bounds.Height}{(s.Primary ? "*" : "")}"));

    public static Rectangle BoundsOf(byte screen)
    {
        var all = Screen.AllScreens;
        return screen < all.Length ? all[screen].Bounds : Screen.PrimaryScreen!.Bounds;
    }

    private StreamOptions? _grabbed;

    // A imagem inteira da tela agora (com cursor e escala), para o codificador de vídeo.
    // "changed" é falso quando nada se mexeu desde a anterior; aí vem a mesma imagem de novo.
    public Bitmap? Grab(StreamOptions options, out bool changed)
    {
        var bounds = BoundsOf(options.Screen);
        var wanted = options with { Fps = 0, Audio = false };
        var duplication = Duplicate(bounds, 1000 / options.Fps, out bool screenChanged);
        var cursor = options.RemoteCursor ? CursorState() : default;
        changed = duplication is null || screenChanged || cursor != _cursor || _grabbed != wanted;
        _cursor = cursor;
        _grabbed = wanted;
        var last = options.Scale < 100 ? _scaled : _bitmap;
        if (!changed && last is not null && last.Size == ScaledSize(bounds, options)) return last;
        changed = true;

        var bitmap = Sized(ref _bitmap, bounds.Size);
        if (duplication is not null) Copy(duplication.Image, bitmap);
        using (var g = Graphics.FromImage(bitmap))
        {
            if (duplication is null) g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
            if (options.RemoteCursor) DrawCursor(g, bounds.Location);
        }
        if (options.Scale >= 100) return bitmap;

        var size = ScaledSize(bounds, options);
        var scaled = Sized(ref _scaled, size);
        using var scaler = Graphics.FromImage(scaled);
        scaler.InterpolationMode = InterpolationMode.Bilinear;
        scaler.DrawImage(bitmap, new Rectangle(Point.Empty, size));
        return scaled;
    }

    // Caminho curto para o vídeo: entrega os pixels da DXGI como estão, sem copiar para um Bitmap.
    // Devolve null quando é preciso desenhar o cursor, reduzir a imagem ou usar o GDI; aí vale o Grab.
    public byte[]? GrabRaw(StreamOptions options, out bool changed, out Size size)
    {
        changed = false;
        size = default;
        if (options.Scale < 100) return null;
        var cursor = options.RemoteCursor ? CursorState() : default;
        if (options.RemoteCursor && (cursor.Item1 & 1) != 0) return null;
        var bounds = BoundsOf(options.Screen);
        var duplication = Duplicate(bounds, 1000 / options.Fps, out bool screenChanged);
        if (duplication is null) return null;
        var wanted = options with { Fps = 0, Audio = false };
        changed = screenChanged || cursor != _cursor || _grabbed != wanted;
        _cursor = cursor;
        _grabbed = wanted;
        size = bounds.Size;
        return duplication.Image;
    }

    private static Size ScaledSize(Rectangle bounds, StreamOptions options) =>
        options.Scale < 100 ? new Size(bounds.Width * options.Scale / 100, bounds.Height * options.Scale / 100) : bounds.Size;

    public static void Pixels(Bitmap bitmap, Action<IntPtr, int> use)
    {
        var data = bitmap.LockBits(new Rectangle(Point.Empty, bitmap.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try { use(data.Scan0, data.Stride); }
        finally { bitmap.UnlockBits(data); }
    }

    // Devolve só o que mudou desde o quadro anterior, ou null se nada mudou.
    // Formato: largura, altura e quantidade (2 bytes cada); para cada pedaço, x, y, largura, altura
    // (2 bytes cada), tamanho (4 bytes) e o JPEG.
    public byte[]? Capture(StreamOptions options, byte quality)
    {
        var bounds = BoundsOf(options.Screen);
        // O que, ao mudar, obriga a mandar a tela inteira.
        var wanted = options with { Fps = 0, Audio = false };

        var duplication = Duplicate(bounds, 1000 / options.Fps, out bool screenChanged);
        var cursor = options.RemoteCursor ? CursorState() : default;
        // Nada se mexeu: nem precisa comparar.
        if (duplication is not null && !screenChanged && cursor == _cursor && _sent == wanted) return null;
        _cursor = cursor;

        var bitmap = Sized(ref _bitmap, bounds.Size);
        if (duplication is not null) Copy(duplication.Image, bitmap);
        using (var g = Graphics.FromImage(bitmap))
        {
            if (duplication is null) g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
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

        var data = bitmap.LockBits(new Rectangle(Point.Empty, bitmap.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            int length = data.Stride * data.Height;
            if (_current.Length != length) _current = new byte[length];
            Marshal.Copy(data.Scan0, _current, 0, length);

            bool full = _sent != wanted || _size != bitmap.Size || _previous.Length != length;
            var areas = Changed(bitmap.Size, data.Stride, full);
            (_current, _previous) = (_previous, _current);
            _size = bitmap.Size;
            _sent = wanted;
            return areas.Count == 0 ? null : Pack(data, areas, quality);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    // Usa a DXGI quando dá; se ela falhar, fica no GDI e tenta de novo daqui a pouco.
    private DesktopDuplication? Duplicate(Rectangle bounds, int timeout, out bool changed)
    {
        changed = false;
        if (_duplication is not null && _duplication.Bounds != bounds) DropDuplication();
        if (_duplication is null && Environment.TickCount64 < _retryDuplication) return null;
        try
        {
            _duplication ??= DesktopDuplication.Create(bounds);
            changed = _duplication.Update(timeout);
            return _duplication;
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or InvalidCastException
            or UnauthorizedAccessException or ArgumentException or NotImplementedException or OutOfMemoryException)
        {
            DropDuplication();
            _retryDuplication = Environment.TickCount64 + 2000;
            return null;
        }
    }

    private void DropDuplication()
    {
        _duplication?.Dispose();
        _duplication = null;
    }

    private static void Copy(byte[] image, Bitmap bitmap)
    {
        var data = bitmap.LockBits(new Rectangle(Point.Empty, bitmap.Size), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        Marshal.Copy(image, 0, data.Scan0, image.Length);
        bitmap.UnlockBits(data);
    }

    private static (int, IntPtr, int, int) CursorState()
    {
        var info = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        return GetCursorInfo(ref info) ? (info.flags, info.hCursor, info.x, info.y) : default;
    }

    // O próximo quadro vai inteiro.
    public void Reset()
    {
        _sent = null;
        _grabbed = null;
    }

    private List<Rectangle> Changed(Size size, int stride, bool full)
    {
        var areas = new List<Rectangle>();
        for (int y = 0; y < size.Height; y += Tile)
        {
            int height = Math.Min(Tile, size.Height - y);
            int start = -1;
            for (int x = 0; x < size.Width + Tile; x += Tile)
            {
                bool changed = x < size.Width && (full || Differs(x, y, Math.Min(Tile, size.Width - x), height, stride));
                if (changed && start < 0) start = x;
                if (changed || start < 0) continue;
                Add(areas, new Rectangle(start, y, Math.Min(x, size.Width) - start, height));
                start = -1;
            }
        }
        return areas;
    }

    private bool Differs(int x, int y, int width, int height, int stride)
    {
        for (int row = y; row < y + height; row++)
        {
            int offset = row * stride + x * 4;
            if (!_current.AsSpan(offset, width * 4).SequenceEqual(_previous.AsSpan(offset, width * 4))) return true;
        }
        return false;
    }

    // Junta com o pedaço de cima quando os dois têm a mesma largura.
    private static void Add(List<Rectangle> areas, Rectangle area)
    {
        int above = areas.FindLastIndex(a => a.X == area.X && a.Width == area.Width && a.Bottom == area.Y
            && a.Height + area.Height <= MaxStripHeight);
        if (above < 0) areas.Add(area);
        else areas[above] = new Rectangle(area.X, areas[above].Y, area.Width, areas[above].Height + area.Height);
    }

    private byte[] Pack(BitmapData data, List<Rectangle> areas, byte quality)
    {
        var images = new byte[areas.Count][];
        Parallel.For(0, areas.Count, i =>
        {
            var area = areas[i];
            // Uma visão do mesmo trecho de memória, sem copiar.
            using var piece = new Bitmap(area.Width, area.Height, data.Stride, PixelFormat.Format32bppRgb,
                data.Scan0 + area.Y * data.Stride + area.X * 4);
            using var parameters = new EncoderParameters(1);
            parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)quality);
            using var stream = new MemoryStream();
            piece.Save(stream, _jpeg, parameters);
            images[i] = stream.ToArray();
        });

        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        writer.Write((ushort)_size.Width);
        writer.Write((ushort)_size.Height);
        writer.Write((ushort)areas.Count);
        for (int i = 0; i < areas.Count; i++)
        {
            writer.Write((ushort)areas[i].X);
            writer.Write((ushort)areas[i].Y);
            writer.Write((ushort)areas[i].Width);
            writer.Write((ushort)areas[i].Height);
            writer.Write(images[i].Length);
            writer.Write(images[i]);
        }
        writer.Flush();
        return output.ToArray();
    }

    private static Bitmap Sized(ref Bitmap? bitmap, Size size)
    {
        if (bitmap is null || bitmap.Size != size)
        {
            bitmap?.Dispose();
            bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppRgb);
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
        DropDuplication();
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
