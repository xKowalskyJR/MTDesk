namespace MTDesk.Video;

// Conversão entre a imagem da tela (BGRA) e o NV12 que o H.264 usa: BT.709, faixa limitada.
internal static class Yuv
{
    // Múltiplo de 16, como os codificadores esperam.
    public static int Align(int value) => (value + 15) & ~15;

    public static int Nv12Size(int width, int height) => width * height * 3 / 2;

    // A imagem pode ser menor que o tamanho alinhado: as bordas repetem o último pixel.
    public static unsafe void FromBgra(IntPtr source, int stride, int width, int height, byte[] target, int codedWidth, int codedHeight)
    {
        var origin = source;
        fixed (byte* dst = target)
        {
            var pinned = (nint)dst;
            Parallel.For(0, codedHeight / 2, row =>
            {
                byte* yPlane = (byte*)pinned;
                byte* uvPlane = (byte*)pinned + codedWidth * codedHeight;
                int top = Math.Min(row * 2, height - 1), bottom = Math.Min(row * 2 + 1, height - 1);
                byte* line0 = (byte*)origin + top * stride, line1 = (byte*)origin + bottom * stride;
                for (int x = 0; x < codedWidth; x += 2)
                {
                    int x0 = Math.Min(x, width - 1) * 4, x1 = Math.Min(x + 1, width - 1) * 4;
                    int b00 = line0[x0], g00 = line0[x0 + 1], r00 = line0[x0 + 2];
                    int b01 = line0[x1], g01 = line0[x1 + 1], r01 = line0[x1 + 2];
                    int b10 = line1[x0], g10 = line1[x0 + 1], r10 = line1[x0 + 2];
                    int b11 = line1[x1], g11 = line1[x1 + 1], r11 = line1[x1 + 2];

                    byte* y0 = yPlane + row * 2 * codedWidth + x;
                    byte* y1 = y0 + codedWidth;
                    y0[0] = Luma(r00, g00, b00);
                    y0[1] = Luma(r01, g01, b01);
                    y1[0] = Luma(r10, g10, b10);
                    y1[1] = Luma(r11, g11, b11);

                    int r = (r00 + r01 + r10 + r11 + 2) >> 2, g = (g00 + g01 + g10 + g11 + 2) >> 2, b = (b00 + b01 + b10 + b11 + 2) >> 2;
                    byte* chroma = uvPlane + row * codedWidth + x;
                    chroma[0] = Clamp(((-26 * r - 87 * g + 112 * b + 128) >> 8) + 128);
                    chroma[1] = Clamp(((112 * r - 102 * g - 10 * b + 128) >> 8) + 128);
                }
            });
        }
    }

    // NV12 com o tamanho alinhado para BGRA só da parte visível.
    public static unsafe void ToBgra(byte[] source, int codedWidth, int codedHeight, byte[] target, int width, int height)
    {
        fixed (byte* src = source)
        fixed (byte* dst = target)
        {
            var from = (nint)src;
            var to = (nint)dst;
            Parallel.For(0, height, row =>
            {
                byte* yRow = (byte*)from + row * codedWidth;
                byte* uvRow = (byte*)from + codedWidth * codedHeight + (row >> 1) * codedWidth;
                int* output = (int*)((byte*)to + row * width * 4);
                for (int x = 0; x < width; x++)
                {
                    int c = (yRow[x] - 16) * 298 + 128;
                    int d = uvRow[x & ~1] - 128, e = uvRow[(x & ~1) + 1] - 128;
                    int r = Clamp((c + 459 * e) >> 8), g = Clamp((c - 55 * d - 136 * e) >> 8), b = Clamp((c + 541 * d) >> 8);
                    output[x] = b | (g << 8) | (r << 16) | (0xFF << 24);
                }
            });
        }
    }

    private static byte Luma(int r, int g, int b) => Clamp(((47 * r + 157 * g + 16 * b + 128) >> 8) + 16);

    private static byte Clamp(int value) => (byte)(value < 0 ? 0 : value > 255 ? 255 : value);
}
