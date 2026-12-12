using System.IO;
using System.Runtime.InteropServices;

namespace NovaShell.Services;

/// <summary>
/// ManagedShell nasconde la taskbar di Windows e la mette in "nascondi automaticamente".
/// Qui si ricorda com'era prima, per rimetterla a posto anche dopo una chiusura improvvisa.
/// </summary>
public static class TaskbarGuard
{
    private const uint ABM_GETSTATE = 4, ABM_SETSTATE = 10;
    private const int SW_SHOWNA = 8;

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        public int Size;
        public IntPtr Window;
        public uint Message, Edge;
        public WindowTools.PixelRect Rect;
        public IntPtr Param;
    }

    [DllImport("shell32.dll")]
    private static extern IntPtr SHAppBarMessage(uint message, ref AppBarData data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string? title);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int command);

    private static string StateFile => Path.Combine(App.DataFolder, "taskbar.txt");

    /// <summary>Da chiamare prima che ManagedShell la nasconda.</summary>
    public static void Remember()
    {
        if (File.Exists(StateFile)) Restore(); // l'ultima volta non c'è stata un'uscita normale
        var data = NewData();
        File.WriteAllText(StateFile, SHAppBarMessage(ABM_GETSTATE, ref data).ToString());
    }

    public static void Restore()
    {
        try
        {
            if (!File.Exists(StateFile)) return;
            var data = NewData();
            data.Param = int.TryParse(File.ReadAllText(StateFile), out int state) ? state : 0;
            SHAppBarMessage(ABM_SETSTATE, ref data);

            ShowWindow(data.Window, SW_SHOWNA);
            for (IntPtr other = IntPtr.Zero; (other = FindWindowEx(IntPtr.Zero, other, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero;)
                ShowWindow(other, SW_SHOWNA);
            File.Delete(StateFile);
        }
        catch (Exception ex)
        {
            App.Log("Taskbar di Windows non ripristinata", ex);
        }
    }

    private static AppBarData NewData() => new()
    { Size = Marshal.SizeOf<AppBarData>(), Window = FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Shell_TrayWnd", null) };
}
