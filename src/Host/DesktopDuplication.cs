using System.Drawing;
using System.Runtime.InteropServices;

namespace MTDesk.Host;

// Captura pela DXGI (Desktop Duplication): a imagem vem direto da placa de vídeo, bem mais rápido
// que o GDI. As chamadas vão pela tabela virtual dos objetos COM para não depender de biblioteca.
internal sealed class DesktopDuplication : IDisposable
{
    private const int WaitTimeout = unchecked((int)0x887A0027);
    private const int NotFound = unchecked((int)0x887A0002);

    private IntPtr _device;
    private IntPtr _context;
    private IntPtr _duplication;
    private IntPtr _staging;
    private bool _hasImage;

    public Rectangle Bounds { get; }

    // Última imagem da área de trabalho, 32 bits por pixel, sem o cursor.
    public byte[] Image { get; }

    private DesktopDuplication(Rectangle bounds)
    {
        Bounds = bounds;
        Image = new byte[bounds.Width * bounds.Height * 4];
    }

    // Lança exceção se este PC ou este monitor não permitirem (aí quem chama usa o GDI).
    public static DesktopDuplication Create(Rectangle bounds)
    {
        var result = new DesktopDuplication(bounds);
        IntPtr factory = IntPtr.Zero, adapter = IntPtr.Zero, output = IntPtr.Zero, output1 = IntPtr.Zero;
        try
        {
            var factoryId = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
            Check(CreateDXGIFactory1(ref factoryId, out factory));
            (adapter, output) = FindOutput(factory, bounds);

            Check(D3D11CreateDevice(adapter, 0, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7,
                out result._device, out _, out result._context));

            var outputId = new Guid("00cddea8-939b-4b83-a340-a685226666cc");
            Check(Marshal.QueryInterface(output, ref outputId, out output1));
            Check(Method<DuplicateOutput>(output1, 22)(output1, result._device, out result._duplication));

            var texture = new TextureDescription
            {
                Width = bounds.Width,
                Height = bounds.Height,
                MipLevels = 1,
                ArraySize = 1,
                Format = 87, // B8G8R8A8
                SampleCount = 1,
                Usage = 3, // leitura pela CPU
                CpuAccess = 0x20000,
            };
            Check(Method<CreateTexture2D>(result._device, 5)(result._device, ref texture, IntPtr.Zero, out result._staging));
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
        finally
        {
            Release(ref output1);
            Release(ref output);
            Release(ref adapter);
            Release(ref factory);
        }
    }

    // Espera até "timeout" ms por uma imagem nova e a copia para Image. Devolve true se a tela mudou.
    public bool Update(int timeout)
    {
        int result = Method<AcquireNextFrame>(_duplication, 8)(_duplication, timeout, out var info, out var resource);
        if (result == WaitTimeout)
        {
            if (!_hasImage) throw new InvalidOperationException("A DXGI ainda não entregou nenhuma imagem.");
            return false;
        }
        Check(result);

        IntPtr texture = IntPtr.Zero;
        try
        {
            // Sem hora de apresentação, só o mouse se mexeu.
            if (info.LastPresentTime == 0 && _hasImage) return false;

            var textureId = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
            Check(Marshal.QueryInterface(resource, ref textureId, out texture));
            Method<CopyResource>(_context, 47)(_context, _staging, texture);

            Check(Method<Map>(_context, 14)(_context, _staging, 0, 1, 0, out var mapped));
            try
            {
                int row = Bounds.Width * 4;
                for (int y = 0; y < Bounds.Height; y++)
                    Marshal.Copy(mapped.Data + y * mapped.RowPitch, Image, y * row, row);
            }
            finally { Method<Unmap>(_context, 15)(_context, _staging, 0); }

            _hasImage = true;
            return true;
        }
        finally
        {
            Release(ref texture);
            Release(ref resource);
            Method<ReleaseFrame>(_duplication, 14)(_duplication);
        }
    }

    public void Dispose()
    {
        Release(ref _staging);
        Release(ref _duplication);
        Release(ref _context);
        Release(ref _device);
    }

    // Procura, em todas as placas de vídeo, a saída que corresponde ao monitor.
    private static (IntPtr Adapter, IntPtr Output) FindOutput(IntPtr factory, Rectangle bounds)
    {
        var enumAdapters = Method<EnumChild>(factory, 12);
        for (int a = 0; enumAdapters(factory, a, out var adapter) != NotFound && adapter != IntPtr.Zero; a++)
        {
            var enumOutputs = Method<EnumChild>(adapter, 7);
            for (int o = 0; enumOutputs(adapter, o, out var output) != NotFound && output != IntPtr.Zero; o++)
            {
                Check(Method<GetOutputDescription>(output, 7)(output, out var description));
                var area = Rectangle.FromLTRB(description.Left, description.Top, description.Right, description.Bottom);
                // Monitor girado entrega a imagem deitada; esse caso fica com o GDI.
                if (area == bounds && description.Rotation <= 1) return (adapter, output);
                Release(ref output);
            }
            Release(ref adapter);
        }
        throw new InvalidOperationException("Monitor não disponível na DXGI.");
    }

    private static T Method<T>(IntPtr instance, int index) where T : Delegate
    {
        var table = Marshal.ReadIntPtr(instance);
        return Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(table, index * IntPtr.Size));
    }

    private static void Release(ref IntPtr instance)
    {
        if (instance != IntPtr.Zero) Marshal.Release(instance);
        instance = IntPtr.Zero;
    }

    private static void Check(int result) => Marshal.ThrowExceptionForHR(result);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OutputDescription
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        public int Left, Top, Right, Bottom;
        public int Attached;
        public int Rotation;
        public IntPtr Monitor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FrameInfo
    {
        public long LastPresentTime, LastMouseUpdateTime;
        public int AccumulatedFrames, RectsCoalesced, ProtectedContentMaskedOut;
        public int PointerX, PointerY, PointerVisible;
        public int MetadataSize, PointerShapeSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TextureDescription
    {
        public int Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality;
        public int Usage, BindFlags, CpuAccess, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Mapped
    {
        public IntPtr Data;
        public int RowPitch, DepthPitch;
    }

    private delegate int EnumChild(IntPtr self, int index, out IntPtr child);
    private delegate int GetOutputDescription(IntPtr self, out OutputDescription description);
    private delegate int DuplicateOutput(IntPtr self, IntPtr device, out IntPtr duplication);
    private delegate int CreateTexture2D(IntPtr self, ref TextureDescription description, IntPtr data, out IntPtr texture);
    private delegate int AcquireNextFrame(IntPtr self, int timeout, out FrameInfo info, out IntPtr resource);
    private delegate int ReleaseFrame(IntPtr self);
    private delegate void CopyResource(IntPtr self, IntPtr destination, IntPtr source);
    private delegate int Map(IntPtr self, IntPtr resource, int subresource, int type, int flags, out Mapped mapped);
    private delegate void Unmap(IntPtr self, IntPtr resource, int subresource);

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(ref Guid id, out IntPtr factory);

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, int flags,
        IntPtr featureLevels, int featureLevelCount, int sdkVersion, out IntPtr device, out int featureLevel, out IntPtr context);
}
