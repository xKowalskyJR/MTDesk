using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace MTDesk;

// Quando a janela trava, anota em que ponto a thread dela está parada e quais DLLs de fora
// do Windows foram carregadas no processo (antivírus, proteção de banco, overlays).
// Só nomes de módulos e funções: nada do conteúdo da memória vai para o log.
public static class HangReport
{
    private const int ContextSize = 1232;
    private const int ContextFlagsOffset = 0x30, RspOffset = 0x98, RbpOffset = 0xA0, RipOffset = 0xF8;
    private const int ContextControlAndInteger = 0x00100003;

    public static string Describe(uint threadId)
    {
        using var process = Process.GetCurrentProcess();
        var modules = process.Modules.Cast<ProcessModule>().ToList();
        var report = new StringBuilder("Diagnóstico do travamento");

        foreach (ProcessThread thread in process.Threads)
        {
            if (thread.Id != threadId) continue;
            report.Append($"\n  estado: {thread.ThreadState}");
            if (thread.ThreadState == System.Diagnostics.ThreadState.Wait) report.Append($" ({thread.WaitReason})");
        }

        foreach (var frame in Stack(process.Handle, threadId, modules))
            report.Append($"\n  em {frame}");

        foreach (var module in modules)
        {
            var company = Company(module);
            if (company.Contains("Microsoft", StringComparison.OrdinalIgnoreCase)) continue;
            if (string.Equals(module.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) continue;
            // Bibliotecas do próprio programa e do .NET.
            if (module.ModuleName is "MTDesk.dll" or "icu.dll" || module.ModuleName.EndsWith("_cor3.dll", StringComparison.OrdinalIgnoreCase)) continue;
            report.Append($"\n  DLL de terceiro: {module.ModuleName} ({(company.Length > 0 ? company : "sem fabricante")})");
        }
        return report.ToString();
    }

    private static string Company(ProcessModule module)
    {
        try { return module.FileVersionInfo.CompanyName?.Trim() ?? ""; }
        catch (Exception e) when (e is FileNotFoundException or Win32Exception) { return ""; }
    }

    private static List<string> Stack(IntPtr process, uint threadId, List<ProcessModule> modules)
    {
        var frames = new List<string>();
        var library = NativeLibrary.Load("dbghelp.dll");
        var tableAccess = NativeLibrary.GetExport(library, "SymFunctionTableAccess64");
        var moduleBase = NativeLibrary.GetExport(library, "SymGetModuleBase64");
        SymInitialize(process, null, true);

        var handle = OpenThread(0x0002 | 0x0008 | 0x0040, false, threadId);
        var memory = Marshal.AllocHGlobal(ContextSize + 16);
        var walk = Marshal.AllocHGlobal(512);
        var addresses = new List<ulong>();
        try
        {
            var context = (IntPtr)(((long)memory + 15) & ~15L);
            Zero(context, ContextSize);
            Zero(walk, 512);
            Marshal.WriteInt32(context, ContextFlagsOffset, ContextControlAndInteger);

            if (handle == IntPtr.Zero || SuspendThread(handle) == uint.MaxValue) return frames;
            try
            {
                if (!GetThreadContext(handle, context)) return frames;
                Address(walk, 0, Marshal.ReadInt64(context, RipOffset));
                Address(walk, 32, Marshal.ReadInt64(context, RbpOffset));
                Address(walk, 48, Marshal.ReadInt64(context, RspOffset));
                while (addresses.Count < 40 && StackWalk64(0x8664, process, handle, walk, context,
                           IntPtr.Zero, tableAccess, moduleBase, IntPtr.Zero))
                {
                    ulong address = (ulong)Marshal.ReadInt64(walk, 0);
                    if (address == 0) break;
                    addresses.Add(address);
                }
            }
            finally { ResumeThread(handle); }

            foreach (var address in addresses)
                frames.Add(Name(process, address, modules));
        }
        finally
        {
            Marshal.FreeHGlobal(memory);
            Marshal.FreeHGlobal(walk);
            if (handle != IntPtr.Zero) CloseHandle(handle);
            SymCleanup(process);
        }
        return frames;
    }

    private static string Name(IntPtr process, ulong address, List<ProcessModule> modules)
    {
        var module = modules.FirstOrDefault(m =>
            address >= (ulong)m.BaseAddress && address < (ulong)m.BaseAddress + (ulong)m.ModuleMemorySize);
        if (module is null) return "código .NET";

        var symbol = Marshal.AllocHGlobal(88 + 512);
        try
        {
            Zero(symbol, 88 + 512);
            Marshal.WriteInt32(symbol, 0, 88);
            Marshal.WriteInt32(symbol, 80, 512);
            return SymFromAddr(process, address, out _, symbol)
                ? $"{module.ModuleName}!{Marshal.PtrToStringAnsi(symbol + 84)}"
                : $"{module.ModuleName}+0x{address - (ulong)module.BaseAddress:X}";
        }
        finally { Marshal.FreeHGlobal(symbol); }
    }

    // ADDRESS64 dentro do STACKFRAME64: endereço, segmento e modo (3 = linear).
    private static void Address(IntPtr frame, int offset, long value)
    {
        Marshal.WriteInt64(frame, offset, value);
        Marshal.WriteInt32(frame, offset + 12, 3);
    }

    private static void Zero(IntPtr memory, int size) => Marshal.Copy(new byte[size], 0, memory, size);

    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll")] private static extern IntPtr OpenThread(uint access, bool inherit, uint threadId);
    [DllImport("kernel32.dll")] private static extern uint SuspendThread(IntPtr thread);
    [DllImport("kernel32.dll")] private static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32.dll")] private static extern bool GetThreadContext(IntPtr thread, IntPtr context);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("dbghelp.dll")] private static extern bool SymInitialize(IntPtr process, string? path, bool invade);
    [DllImport("dbghelp.dll")] private static extern bool SymCleanup(IntPtr process);
    [DllImport("dbghelp.dll")] private static extern bool SymFromAddr(IntPtr process, ulong address, out ulong displacement, IntPtr symbol);

    [DllImport("dbghelp.dll")]
    private static extern bool StackWalk64(uint machine, IntPtr process, IntPtr thread, IntPtr frame, IntPtr context,
        IntPtr readMemory, IntPtr functionTableAccess, IntPtr getModuleBase, IntPtr translateAddress);
}
