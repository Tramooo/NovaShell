using System.Runtime.InteropServices;

namespace NovaShell.Services;

/// <summary>Nasconde le icone sul desktop di explorer, solo finché NovaShell è aperta.</summary>
public static class DesktopIcons
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? className, string? title);

    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(IntPtr hWnd, int command);

    public static bool Exist => Find() != IntPtr.Zero;

    public static void Show(bool visible)
    {
        IntPtr icons = Find();
        if (icons != IntPtr.Zero) ShowWindowAsync(icons, visible ? 8 : 0);
    }

    private static IntPtr Find()
    {
        IntPtr view = FindWindowEx(FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Progman", null), IntPtr.Zero, "SHELLDLL_DefView", null);
        // Con alcuni sfondi Windows sposta il desktop dentro una finestra WorkerW
        for (IntPtr worker = IntPtr.Zero;
             view == IntPtr.Zero && (worker = FindWindowEx(IntPtr.Zero, worker, "WorkerW", null)) != IntPtr.Zero;)
            view = FindWindowEx(worker, IntPtr.Zero, "SHELLDLL_DefView", null);

        return view == IntPtr.Zero ? IntPtr.Zero : FindWindowEx(view, IntPtr.Zero, "SysListView32", null);
    }
}
