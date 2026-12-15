using System.Runtime.InteropServices;

namespace MTDesk.Ui;

// Teclas que o Windows trataria sozinho (Iniciar, Alt+Tab, Ctrl+Esc) vão só para o computador remoto
// enquanto esta janela estiver ativa. Fora dela, nada muda.
public partial class RemoteWindow
{
    private const int WH_KEYBOARD_LL = 13;
    private const uint VK_TAB = 0x09, VK_ESCAPE = 0x1B, VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_CONTROL = 0x11;
    private const uint FlagExtended = 0x01, FlagAlt = 0x20, FlagInjected = 0x10;

    private delegate IntPtr LowLevelProc(int code, IntPtr wParam, IntPtr lParam);

    private IntPtr _hook;
    // Guardado num campo: se o coletor de lixo levar o delegate, o gancho para de funcionar.
    private LowLevelProc? _hookProc;

    private void InitializeKeyboardGrab()
    {
        Activated += (_, _) => Grab();
        Deactivated += (_, _) => Ungrab();
        Closed += (_, _) => Ungrab();
    }

    private void Grab()
    {
        if (_hook != IntPtr.Zero) return;
        _hookProc = OnLowLevelKey;
        _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _hookProc, GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero) Log.Write($"gancho do teclado não instalado: erro {Marshal.GetLastWin32Error()}");
    }

    private void Ungrab()
    {
        if (_hook == IntPtr.Zero) return;
        UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
        _hookProc = null;
    }

    private IntPtr OnLowLevelKey(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && _connection is not null && IsActive)
        {
            var data = Marshal.PtrToStructure<KeyboardHookData>(lParam);
            long message = wParam.ToInt64();
            bool down = message is 0x100 or 0x104, up = message is 0x101 or 0x105;
            if (down && data.Vk == 0x47 && (data.Flags & FlagAlt) != 0 && (GetAsyncKeyState((int)VK_CONTROL) & 0x8000) != 0)
            {
                Dispatcher.BeginInvoke(() =>
                {
                    SetGameMode(!_game);
                    ReleaseAll();
                });
                return 1;
            }
            if ((down || up) && (data.Flags & FlagInjected) == 0 && Reserved(data))
            {
                var key = ((ushort)data.Vk, (ushort)data.Scan, (data.Flags & FlagExtended) != 0);
                if (down) _keys.Add(key); else _keys.Remove(key);
                SendKey(key, down);
                return 1;
            }
        }
        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    private static bool Reserved(KeyboardHookData key)
    {
        if (key.Vk is VK_LWIN or VK_RWIN) return true;
        bool alt = (key.Flags & FlagAlt) != 0;
        bool control = (GetAsyncKeyState((int)VK_CONTROL) & 0x8000) != 0;
        return (key.Vk == VK_TAB && alt) || (key.Vk == VK_ESCAPE && (alt || control));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardHookData
    {
        public uint Vk, Scan, Flags, Time;
        public UIntPtr Extra;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int id, LowLevelProc proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
}
