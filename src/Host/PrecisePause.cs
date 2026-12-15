using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MTDesk.Host;

// Espera de alguns milissegundos que não arredonda para o relógio de 15 ms do Windows.
// Sem isto o intervalo entre quadros cai para múltiplos de ~15 ms e o vídeo não passa de 30 quadros por segundo.
internal sealed class PrecisePause : IDisposable
{
    private const uint HighResolution = 0x2, AllAccess = 0x1F0003;

    private readonly ManualResetEvent? _timer;

    public PrecisePause()
    {
        try
        {
            var handle = CreateWaitableTimerEx(IntPtr.Zero, null, HighResolution, AllAccess);
            if (handle != IntPtr.Zero) _timer = new ManualResetEvent(false) { SafeWaitHandle = new SafeWaitHandle(handle, true) };
        }
        catch (EntryPointNotFoundException) { }
    }

    public void Wait(double milliseconds, CancellationToken stop)
    {
        if (milliseconds <= 0) return;
        if (_timer is null)
        {
            stop.WaitHandle.WaitOne((int)Math.Ceiling(milliseconds));
            return;
        }
        long due = -(long)(milliseconds * 10_000);
        if (!SetWaitableTimer(_timer.SafeWaitHandle.DangerousGetHandle(), ref due, 0, IntPtr.Zero, IntPtr.Zero, false))
        {
            stop.WaitHandle.WaitOne((int)Math.Ceiling(milliseconds));
            return;
        }
        WaitHandle.WaitAny([_timer, stop.WaitHandle]);
    }

    public void Dispose() => _timer?.Dispose();

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWaitableTimerEx(IntPtr attributes, string? name, uint flags, uint access);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWaitableTimer(IntPtr timer, ref long dueTime, int period, IntPtr completion, IntPtr argument,
        [MarshalAs(UnmanagedType.Bool)] bool resume);
}
