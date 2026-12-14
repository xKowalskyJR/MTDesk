using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace MTDesk;

// Recusa DLLs que outros programas injetam por ganchos de teclado, mouse e janela
// (atalhos de placa de vídeo, overlays e afins), que podem travar a janela.
internal static class HookBlock
{
    private const int ExtensionPointDisablePolicy = 6;

#pragma warning disable CA2255 // precisa rodar antes de existir qualquer janela
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Apply()
    {
        uint disableExtensionPoints = 1;
        SetProcessMitigationPolicy(ExtensionPointDisablePolicy, ref disableExtensionPoints, sizeof(uint));
    }

    [DllImport("kernel32.dll")]
    private static extern bool SetProcessMitigationPolicy(int policy, ref uint flags, nint size);
}