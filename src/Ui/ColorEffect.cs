using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Media3D;
using MTDesk.Video;

namespace MTDesk.Ui;

// Realça saturação e contraste da imagem remota, feito pela placa de vídeo na hora de desenhar.
// O sombreador é compilado na primeira vez, com o compilador do próprio Windows.
public sealed class ColorEffect : ShaderEffect
{
    private const string Source = """
        sampler2D input : register(s0);
        float4 adjust : register(c0);
        float4 main(float2 uv : TEXCOORD) : COLOR
        {
            float4 c = tex2D(input, uv);
            float luma = dot(c.rgb, float3(0.2126, 0.7152, 0.0722));
            float3 s = lerp(luma.xxx, c.rgb, adjust.x);
            s = (s - 0.5) * adjust.y + 0.5;
            return float4(saturate(s), c.a);
        }
        """;

    private static PixelShader? _shader;
    private static bool _failed;

    public static readonly DependencyProperty InputProperty = RegisterPixelShaderSamplerProperty("Input", typeof(ColorEffect), 0);

    public static readonly DependencyProperty AdjustProperty = DependencyProperty.Register("Adjust", typeof(Point4D), typeof(ColorEffect),
        new UIPropertyMetadata(new Point4D(1, 1, 0, 0), PixelShaderConstantCallback(0)));

    private ColorEffect(PixelShader shader, double saturation, double contrast)
    {
        PixelShader = shader;
        Adjust = new Point4D(saturation, contrast, 0, 0);
        UpdateShaderValue(InputProperty);
    }

    public Point4D Adjust
    {
        get => (Point4D)GetValue(AdjustProperty);
        set => SetValue(AdjustProperty, value);
    }

    // Nulo se o Windows não compilou o sombreador: a imagem segue sem o realce.
    public static ColorEffect? Create(double saturation, double contrast)
    {
        if (_shader is null && !_failed)
        {
            try
            {
                var bytes = Compile();
                _shader = new PixelShader();
                _shader.SetStreamSource(new MemoryStream(bytes));
            }
            catch (Exception e) when (e is COMException or DllNotFoundException or EntryPointNotFoundException or InvalidOperationException or IOException)
            {
                _failed = true;
                Log.Write($"realce de cor indisponível: {e.Message}");
            }
        }
        return _shader is null ? null : new ColorEffect(_shader, saturation, contrast);
    }

    private static byte[] Compile()
    {
        var code = Encoding.ASCII.GetBytes(Source);
        int result = D3DCompile(code, (IntPtr)code.Length, null, IntPtr.Zero, IntPtr.Zero, "main", "ps_2_0", 0, 0, out var blob, out var errors);
        try
        {
            if (result < 0) throw new InvalidOperationException("O sombreador não compilou.");
            var pointer = Mf.Method<GetPointer>(blob, 3)(blob);
            int size = (int)Mf.Method<GetSize>(blob, 4)(blob);
            var bytes = new byte[size];
            Marshal.Copy(pointer, bytes, 0, size);
            return bytes;
        }
        finally
        {
            Mf.Release(ref errors);
            Mf.Release(ref blob);
        }
    }

    private delegate IntPtr GetPointer(IntPtr self);
    private delegate UIntPtr GetSize(IntPtr self);

    [DllImport("d3dcompiler_47.dll")]
    private static extern int D3DCompile(byte[] source, IntPtr length, string? name, IntPtr defines, IntPtr include,
        string entry, string target, uint flags, uint effectFlags, out IntPtr code, out IntPtr errors);
}
