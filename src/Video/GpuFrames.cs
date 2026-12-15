using System.Runtime.InteropServices;

namespace MTDesk.Video;

// Dispositivo Direct3D 11 para o decodificador H.264 trabalhar na placa de vídeo, e a leitura dos quadros que ele entrega.
// Os objetos COM são chamados pela tabela virtual, como no resto do programa.
internal sealed class GpuFrames : IDisposable
{
    private static readonly Guid TextureId = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    private static readonly Guid DxgiBufferId = new("e7174cfa-1c9e-48b1-8866-626226bfc258");
    private const int Nv12 = 103;

    private IntPtr _device, _context, _manager, _staging;
    private int _stagingWidth, _stagingHeight;

    public IntPtr Manager => _manager;
    public IntPtr Device => _device;
    public IntPtr Context => _context;

    // A textura (e a posição dela) onde o decodificador deixou o quadro. Quem chama devolve a textura com Release.
    public IntPtr Texture(IntPtr sample, out uint index)
    {
        IntPtr buffer = IntPtr.Zero, dxgi = IntPtr.Zero;
        try
        {
            Mf.Check(Mf.Method<GetBuffer>(sample, 40)(sample, 0, out buffer));
            var id = DxgiBufferId;
            Mf.Check(Marshal.QueryInterface(buffer, ref id, out dxgi));
            var textureId = TextureId;
            Mf.Check(Mf.Method<GetResource>(dxgi, 3)(dxgi, ref textureId, out var resource));
            Mf.Check(Mf.Method<GetSubresource>(dxgi, 4)(dxgi, out index));
            return resource;
        }
        finally
        {
            Mf.Release(ref dxgi);
            Mf.Release(ref buffer);
        }
    }

    public static GpuFrames Create()
    {
        var frames = new GpuFrames();
        try
        {
            // VIDEO_SUPPORT (0x800) e BGRA_SUPPORT (0x20).
            Mf.Check(D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0x800 | 0x20, IntPtr.Zero, 0, 7, out frames._device, out _, out frames._context));

            var protectId = new Guid("9b7e4e00-342c-4106-a19f-4f2704f689f0");
            if (Marshal.QueryInterface(frames._device, ref protectId, out var multithread) >= 0)
            {
                try { Mf.Method<SetProtected>(multithread, 5)(multithread, 1); }
                finally { Marshal.Release(multithread); }
            }

            Mf.Check(MFCreateDXGIDeviceManager(out uint token, out frames._manager));
            Mf.Check(Mf.Method<ResetDevice>(frames._manager, 7)(frames._manager, frames._device, token));
            return frames;
        }
        catch
        {
            frames.Dispose();
            throw;
        }
    }

    // Copia o NV12 de um quadro decodificado na placa de vídeo para a memória, sem folga nas linhas.
    public void Read(IntPtr sample, byte[] target, int width, int height)
    {
        IntPtr buffer = IntPtr.Zero, dxgi = IntPtr.Zero, resource = IntPtr.Zero;
        try
        {
            Mf.Check(Mf.Method<GetBuffer>(sample, 40)(sample, 0, out buffer));
            var id = DxgiBufferId;
            Mf.Check(Marshal.QueryInterface(buffer, ref id, out dxgi));
            var textureId = TextureId;
            Mf.Check(Mf.Method<GetResource>(dxgi, 3)(dxgi, ref textureId, out resource));
            Mf.Check(Mf.Method<GetSubresource>(dxgi, 4)(dxgi, out uint index));

            Mf.Method<GetDescription>(resource, 10)(resource, out var description);
            if (description.Width < width || description.Height < height) throw new InvalidOperationException("Quadro menor que o esperado.");
            EnsureStaging(description.Width, description.Height);

            Mf.Method<CopySubresource>(_context, 46)(_context, _staging, 0, 0, 0, 0, resource, index, IntPtr.Zero);
            Mf.Check(Mf.Method<Map>(_context, 14)(_context, _staging, 0, 1, 0, out var mapped));
            try
            {
                for (int row = 0; row < height; row++)
                    Marshal.Copy(mapped.Data + row * mapped.RowPitch, target, row * width, width);
                var chroma = mapped.Data + mapped.RowPitch * description.Height;
                int start = width * height;
                for (int row = 0; row < height / 2; row++)
                    Marshal.Copy(chroma + row * mapped.RowPitch, target, start + row * width, width);
            }
            finally { Mf.Method<Unmap>(_context, 15)(_context, _staging, 0); }
        }
        finally
        {
            Mf.Release(ref resource);
            Mf.Release(ref dxgi);
            Mf.Release(ref buffer);
        }
    }

    private void EnsureStaging(int width, int height)
    {
        if (_staging != IntPtr.Zero && _stagingWidth == width && _stagingHeight == height) return;
        Mf.Release(ref _staging);
        var description = new TextureDescription
        {
            Width = width,
            Height = height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Nv12,
            SampleCount = 1,
            Usage = 3, // leitura pela CPU
            CpuAccess = 0x20000,
        };
        Mf.Check(Mf.Method<CreateTexture2D>(_device, 5)(_device, ref description, IntPtr.Zero, out _staging));
        (_stagingWidth, _stagingHeight) = (width, height);
    }

    public void Dispose()
    {
        Mf.Release(ref _staging);
        Mf.Release(ref _manager);
        Mf.Release(ref _context);
        Mf.Release(ref _device);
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

    private delegate int SetProtected(IntPtr self, int protect);
    private delegate int ResetDevice(IntPtr self, IntPtr device, uint token);
    private delegate int GetBuffer(IntPtr self, uint index, out IntPtr buffer);
    private delegate int GetResource(IntPtr self, ref Guid id, out IntPtr resource);
    private delegate int GetSubresource(IntPtr self, out uint index);
    private delegate void GetDescription(IntPtr self, out TextureDescription description);
    private delegate int CreateTexture2D(IntPtr self, ref TextureDescription description, IntPtr data, out IntPtr texture);
    private delegate void CopySubresource(IntPtr self, IntPtr destination, uint destinationIndex, uint x, uint y, uint z, IntPtr source, uint sourceIndex, IntPtr box);
    private delegate int Map(IntPtr self, IntPtr resource, int subresource, int type, int flags, out Mapped mapped);
    private delegate void Unmap(IntPtr self, IntPtr resource, int subresource);

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, int flags,
        IntPtr featureLevels, int featureLevelCount, int sdkVersion, out IntPtr device, out int featureLevel, out IntPtr context);

    [DllImport("mfplat.dll")]
    private static extern int MFCreateDXGIDeviceManager(out uint token, out IntPtr manager);
}
