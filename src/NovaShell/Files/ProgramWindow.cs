using System.IO;
using System.Runtime.InteropServices;

namespace NovaShell.Files;

/// <summary>La finestra di un programma, anche se sta in un altro workspace: lì NovaShell la nasconde, e la tiene in un elenco.</summary>
internal static class ProgramWindow
{
    private delegate bool Visit(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")] private static extern bool EnumWindows(Visit visit, IntPtr parameter);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int process);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern int GetWindowTextLengthW(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint which);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);

    /// <summary>Zero se non ne ha una: un servizio, o un programma in sottofondo.</summary>
    public static IntPtr Of(int process)
    {
        const uint owner = 4;
        var elsewhere = Hidden();
        IntPtr found = IntPtr.Zero;
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out int its);
            if (its != process || GetWindow(window, owner) != IntPtr.Zero || GetWindowTextLengthW(window) == 0) return true;
            if (!IsWindowVisible(window) && !elsewhere.Contains(window)) return true;
            found = window;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    private static HashSet<IntPtr> Hidden()
    {
        try
        {
            return File.ReadLines(Path.Combine(App.DataFolder, "finestre-nascoste.txt"))
                .Select(l => long.TryParse(l.Split(' ')[0], out long window) ? (IntPtr)window : IntPtr.Zero).ToHashSet();
        }
        catch (IOException)
        {
            return []; // NovaShell è chiusa, o la sta scrivendo adesso
        }
    }

    public static void Show(IntPtr window)
    {
        const int showInPlace = 8, restore = 9;
        if (IsIconic(window)) ShowWindow(window, restore);
        else if (!IsWindowVisible(window)) ShowWindow(window, showInPlace); // vedendola tornare, NovaShell va nel suo workspace
        SetForegroundWindow(window);
    }
}
