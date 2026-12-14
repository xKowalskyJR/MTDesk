using System.Runtime.InteropServices;
using System.Text;

namespace MTDesk;

// O arrastar e soltar clássico funciona mesmo com o MTDesk como administrador; o do WPF não.
internal static class FileDrop
{
    public const int WM_DROPFILES = 0x233;
    private const int WM_COPYDATA = 0x4A, WM_COPYGLOBALDATA = 0x49;

    public static void Accept(IntPtr window)
    {
        RevokeDragDrop(window);
        DragAcceptFiles(window, true);
        foreach (int message in new[] { WM_DROPFILES, WM_COPYDATA, WM_COPYGLOBALDATA })
            ChangeWindowMessageFilterEx(window, message, 1, IntPtr.Zero);
    }

    public static string[] Read(IntPtr drop)
    {
        var paths = new string[DragQueryFile(drop, uint.MaxValue, null, 0)];
        for (uint i = 0; i < paths.Length; i++)
        {
            var name = new StringBuilder((int)DragQueryFile(drop, i, null, 0) + 1);
            DragQueryFile(drop, i, name, name.Capacity);
            paths[i] = name.ToString();
        }
        DragFinish(drop);
        return paths;
    }

    [DllImport("ole32.dll")] private static extern int RevokeDragDrop(IntPtr window);
    [DllImport("shell32.dll")] private static extern void DragAcceptFiles(IntPtr window, bool accept);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "DragQueryFileW")]
    private static extern uint DragQueryFile(IntPtr drop, uint index, StringBuilder? name, int length);
    [DllImport("shell32.dll")] private static extern void DragFinish(IntPtr drop);
    [DllImport("user32.dll")] private static extern bool ChangeWindowMessageFilterEx(IntPtr window, int message, int action, IntPtr info);
}
