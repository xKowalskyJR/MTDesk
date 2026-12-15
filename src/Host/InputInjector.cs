using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MTDesk.Host;

public sealed class InputInjector
{
    private const uint MOVE = 0x0001, ABSOLUTE = 0x8000, VIRTUALDESK = 0x4000, WHEEL = 0x0800, HWHEEL = 0x1000;
    private const uint KEY_EXTENDED = 0x0001, KEY_UP = 0x0002, KEY_SCANCODE = 0x0008;
    private const ushort VK_PAUSE = 0x13, VK_NUMLOCK = 0x90, VK_SNAPSHOT = 0x2C;

    private readonly HashSet<MouseButtons> _buttons = new();
    private readonly HashSet<(ushort Vk, ushort Scan, bool Extended)> _keys = new();

    // Em jogos o mouse é lido por movimento, não por posição: com isto ligado, as posições absolutas são ignoradas.
    public bool Relative { get; set; }

    // Monitor que quem controla está vendo.
    public Rectangle Target { get; set; } = Screen.PrimaryScreen!.Bounds;

    // x e y vão de 0 a 65535 dentro do monitor escolhido; o Windows espera a posição na área de todos eles.
    public void MouseDelta(short dx, short dy) => SendMouse(MOVE, dx, dy, 0);

    public void MouseMove(ushort x, ushort y)
    {
        if (Relative) return;
        var all = SystemInformation.VirtualScreen;
        double left = Target.X + x / 65535.0 * (Target.Width - 1) - all.X;
        double top = Target.Y + y / 65535.0 * (Target.Height - 1) - all.Y;
        SendMouse(MOVE | ABSOLUTE | VIRTUALDESK,
            (int)Math.Round(left * 65535 / (all.Width - 1)), (int)Math.Round(top * 65535 / (all.Height - 1)), 0);
    }

    // Mexe um ponto e volta, para quem está arrastando perceber a janela nova sob o cursor.
    public void Nudge()
    {
        SendMouse(MOVE, 1, 0, 0);
        SendMouse(MOVE, -1, 0, 0);
    }

    public void MouseButton(MouseButtons button, bool down)
    {
        (uint downFlag, uint upFlag, int data) = button switch
        {
            MouseButtons.Left => (0x0002u, 0x0004u, 0),
            MouseButtons.Right => (0x0008u, 0x0010u, 0),
            MouseButtons.Middle => (0x0020u, 0x0040u, 0),
            MouseButtons.XButton1 => (0x0080u, 0x0100u, 1),
            MouseButtons.XButton2 => (0x0080u, 0x0100u, 2),
            _ => (0u, 0u, 0),
        };
        if (downFlag == 0) return;
        if (down) _buttons.Add(button); else _buttons.Remove(button);
        SendMouse(down ? downFlag : upFlag, 0, 0, data);
    }

    public void Wheel(short delta, bool horizontal) => SendMouse(horizontal ? HWHEEL : WHEEL, 0, 0, delta);

    public void Key(ushort vk, ushort scan, bool extended, bool down)
    {
        if (down) _keys.Add((vk, scan, extended)); else _keys.Remove((vk, scan, extended));

        bool useScan = scan != 0 && vk is not (VK_PAUSE or VK_NUMLOCK or VK_SNAPSHOT);
        var input = new INPUT { type = 1 };
        input.u.ki = new KEYBDINPUT
        {
            wVk = useScan ? (ushort)0 : vk,
            wScan = useScan ? scan : (ushort)0,
            dwFlags = (useScan ? KEY_SCANCODE : 0) | (extended ? KEY_EXTENDED : 0) | (down ? 0 : KEY_UP),
        };
        Send(input);
    }

    public void ReleaseAll()
    {
        foreach (var key in _keys.ToArray()) Key(key.Vk, key.Scan, key.Extended, false);
        foreach (var button in _buttons.ToArray()) MouseButton(button, false);
    }

    private static void SendMouse(uint flags, int x, int y, int data)
    {
        var input = new INPUT { type = 0 };
        input.u.mi = new MOUSEINPUT { dx = x, dy = y, mouseData = data, dwFlags = flags };
        Send(input);
    }

    private static long _refused;

    // Vira verdadeiro (uma vez) quando o Windows recusa a entrada: acontece se a janela em primeiro plano roda como administrador e o MTDesk não.
    public static bool Refused => Interlocked.Read(ref _refused) > 0;

    private static void Send(INPUT input)
    {
        if (SendInput(1, [input], Marshal.SizeOf<INPUT>()) == 0) Interlocked.Increment(ref _refused);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT { public uint type; public UNION u; }

    [StructLayout(LayoutKind.Explicit)]
    private struct UNION
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT { public int dx; public int dy; public int mouseData; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT { public ushort wVk; public ushort wScan; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, INPUT[] inputs, int size);
}
