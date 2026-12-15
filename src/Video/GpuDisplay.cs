using System.Runtime.InteropServices;

namespace MTDesk.Video;

// Mostra o quadro decodificado sem passar pela CPU: o processador de vídeo da placa converte o NV12 em cores
// direto para uma textura que o WPF desenha (D3DImage). A textura é criada no Direct3D 9 e aberta no 11.
internal sealed class GpuDisplay : IDisposable
{
    private static readonly Guid VideoDeviceId = new("10ec4d5b-975a-4689-b9e4-d0aac30fe333");
    private static readonly Guid VideoContextId = new("61f21c45-3c0e-4a74-9cea-67100d9ad5e4");
    private static readonly Guid TextureId = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    private const uint SdkVersion = 32, Hal = 1, A8R8G8B8 = 21, RenderTarget = 1;
    private const uint HardwareVertex = 0x40, Multithreaded = 0x4, FpuPreserve = 0x2;
    // BT.709, faixa limitada (16-235) na entrada; cores completas (0-255) na saída.
    private const uint InputColor = (1u << 2) | (1u << 4), OutputColor = 0;

    private readonly GpuFrames _gpu;
    private IntPtr _d3d9, _device9, _texture9, _surface9, _target, _videoDevice, _videoContext, _enumerator, _processor, _outputView;
    private IntPtr _shared;

    public IntPtr Surface => _surface9;
    public int Width { get; private set; }
    public int Height { get; private set; }

    public GpuDisplay(GpuFrames gpu)
    {
        _gpu = gpu;
        try
        {
            var deviceId = VideoDeviceId;
            Mf.Check(Marshal.QueryInterface(gpu.Device, ref deviceId, out _videoDevice));
            var contextId = VideoContextId;
            Mf.Check(Marshal.QueryInterface(gpu.Context, ref contextId, out _videoContext));

            Mf.Check(Direct3DCreate9Ex(SdkVersion, out _d3d9));
            var parameters = new PresentParameters
            {
                BackBufferWidth = 1,
                BackBufferHeight = 1,
                SwapEffect = 1,
                DeviceWindow = GetDesktopWindow(),
                Windowed = 1,
            };
            Mf.Check(Mf.Method<CreateDeviceEx>(_d3d9, 20)(_d3d9, 0, Hal, parameters.DeviceWindow,
                HardwareVertex | Multithreaded | FpuPreserve, ref parameters, IntPtr.Zero, out _device9));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    // Prepara o destino e o processador para o tamanho do quadro.
    private void Resize(int width, int height)
    {
        ReleaseTarget();
        _shared = IntPtr.Zero;
        Mf.Check(Mf.Method<CreateTexture>(_device9, 23)(_device9, (uint)width, (uint)height, 1, RenderTarget, A8R8G8B8, 0, out _texture9, ref _shared));
        Mf.Check(Mf.Method<GetSurfaceLevel>(_texture9, 18)(_texture9, 0, out _surface9));
        var id = TextureId;
        Mf.Check(Mf.Method<OpenSharedResource>(_gpu.Device, 28)(_gpu.Device, _shared, ref id, out _target));

        var content = new ContentDescription
        {
            InputRateNumerator = 60,
            InputRateDenominator = 1,
            InputWidth = (uint)width,
            InputHeight = (uint)height,
            OutputRateNumerator = 60,
            OutputRateDenominator = 1,
            OutputWidth = (uint)width,
            OutputHeight = (uint)height,
            Usage = 1,
        };
        Mf.Check(Mf.Method<CreateEnumerator>(_videoDevice, 10)(_videoDevice, ref content, out _enumerator));
        Mf.Check(Mf.Method<CreateProcessor>(_videoDevice, 4)(_videoDevice, _enumerator, 0, out _processor));
        var view = new OutputViewDescription { Dimension = 1 };
        Mf.Check(Mf.Method<CreateOutputView>(_videoDevice, 9)(_videoDevice, _target, _enumerator, ref view, out _outputView));

        var rect = new NativeRect { Right = width, Bottom = height };
        Mf.Method<SetOutputRect>(_videoContext, 13)(_videoContext, _processor, 1, ref rect);
        uint output = OutputColor, input = InputColor;
        Mf.Method<SetOutputColorSpace>(_videoContext, 15)(_videoContext, _processor, ref output);
        Mf.Method<SetStreamColorSpace>(_videoContext, 28)(_videoContext, _processor, 0, ref input);
        Mf.Method<SetStreamRect>(_videoContext, 30)(_videoContext, _processor, 0, 1, ref rect);
        Mf.Method<SetStreamRect>(_videoContext, 31)(_videoContext, _processor, 0, 1, ref rect);
        (Width, Height) = (width, height);
    }

    // Converte o quadro do decodificador (textura NV12 e posição nela) para a textura do WPF.
    public void Show(IntPtr texture, uint index, int width, int height)
    {
        if (width != Width || height != Height || _processor == IntPtr.Zero) Resize(width, height);
        var description = new InputViewDescription { Dimension = 1, ArraySlice = index };
        Mf.Check(Mf.Method<CreateInputView>(_videoDevice, 8)(_videoDevice, texture, _enumerator, ref description, out var input));
        try
        {
            var stream = new Stream { Enable = 1, InputSurface = input };
            Mf.Check(Mf.Method<Blt>(_videoContext, 53)(_videoContext, _processor, _outputView, 0, 1, ref stream));
        }
        finally { Mf.Release(ref input); }
        // Sem isto o WPF pode ler a textura antes de a placa terminar de escrever.
        Mf.Method<Flush>(_gpu.Context, 111)(_gpu.Context);
    }

    private void ReleaseTarget()
    {
        Mf.Release(ref _outputView);
        Mf.Release(ref _processor);
        Mf.Release(ref _enumerator);
        Mf.Release(ref _target);
        Mf.Release(ref _surface9);
        Mf.Release(ref _texture9);
    }

    public void Dispose()
    {
        ReleaseTarget();
        Mf.Release(ref _videoContext);
        Mf.Release(ref _videoDevice);
        Mf.Release(ref _device9);
        Mf.Release(ref _d3d9);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PresentParameters
    {
        public uint BackBufferWidth, BackBufferHeight, BackBufferFormat, BackBufferCount, MultiSampleType, MultiSampleQuality, SwapEffect;
        public IntPtr DeviceWindow;
        public int Windowed, EnableAutoDepthStencil;
        public uint AutoDepthStencilFormat, Flags, RefreshRate, PresentationInterval;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ContentDescription
    {
        public uint FrameFormat, InputRateNumerator, InputRateDenominator, InputWidth, InputHeight;
        public uint OutputRateNumerator, OutputRateDenominator, OutputWidth, OutputHeight, Usage;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InputViewDescription { public uint FourCC, Dimension, MipSlice, ArraySlice; }

    [StructLayout(LayoutKind.Sequential)]
    private struct OutputViewDescription { public uint Dimension, MipSlice, FirstSlice, Size; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Stream
    {
        public int Enable;
        public uint OutputIndex, InputFrame, PastFrames, FutureFrames;
        public IntPtr PastSurfaces, InputSurface, FutureSurfaces, PastSurfacesRight, InputSurfaceRight, FutureSurfacesRight;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    private delegate int CreateDeviceEx(IntPtr self, uint adapter, uint type, IntPtr window, uint flags, ref PresentParameters parameters, IntPtr mode, out IntPtr device);
    private delegate int CreateTexture(IntPtr self, uint width, uint height, uint levels, uint usage, uint format, uint pool, out IntPtr texture, ref IntPtr shared);
    private delegate int GetSurfaceLevel(IntPtr self, uint level, out IntPtr surface);
    private delegate int OpenSharedResource(IntPtr self, IntPtr handle, ref Guid id, out IntPtr resource);
    private delegate int CreateEnumerator(IntPtr self, ref ContentDescription description, out IntPtr enumerator);
    private delegate int CreateProcessor(IntPtr self, IntPtr enumerator, uint index, out IntPtr processor);
    private delegate int CreateOutputView(IntPtr self, IntPtr resource, IntPtr enumerator, ref OutputViewDescription description, out IntPtr view);
    private delegate int CreateInputView(IntPtr self, IntPtr resource, IntPtr enumerator, ref InputViewDescription description, out IntPtr view);
    private delegate void SetOutputRect(IntPtr self, IntPtr processor, int enable, ref NativeRect rect);
    private delegate void SetStreamRect(IntPtr self, IntPtr processor, uint stream, int enable, ref NativeRect rect);
    private delegate void SetOutputColorSpace(IntPtr self, IntPtr processor, ref uint colorSpace);
    private delegate void SetStreamColorSpace(IntPtr self, IntPtr processor, uint stream, ref uint colorSpace);
    private delegate int Blt(IntPtr self, IntPtr processor, IntPtr output, uint frame, uint count, ref Stream stream);
    private delegate void Flush(IntPtr self);

    [DllImport("d3d9.dll")]
    private static extern int Direct3DCreate9Ex(uint version, out IntPtr device);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDesktopWindow();
}
