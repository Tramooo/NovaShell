using System.Globalization;
using System.Runtime.InteropServices;

namespace NovaShell.Services;

/// <summary>Le lingue della tastiera installate in Windows e quella in uso.</summary>
public static class KeyboardLayouts
{
    private const int WM_INPUTLANGCHANGEREQUEST = 0x50;

    [DllImport("user32.dll")] private static extern int GetKeyboardLayoutList(int count, IntPtr[]? list);
    [DllImport("user32.dll")] private static extern IntPtr GetKeyboardLayout(uint thread);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr pid);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    private static IntPtr[] Installed()
    {
        var list = new IntPtr[GetKeyboardLayoutList(0, null)];
        GetKeyboardLayoutList(list.Length, list);
        return list;
    }

    private static ushort LanguageOf(IntPtr layout) => (ushort)(layout.ToInt64() & 0xFFFF);

    /// <summary>Quella della finestra attiva; null se ce n'è una sola, e quindi non c'è niente da cambiare.</summary>
    public static (IntPtr layout, string code, string name)? Read()
    {
        if (GetKeyboardLayoutList(0, null) < 2) return null;
        IntPtr layout = GetKeyboardLayout(GetWindowThreadProcessId(WindowTools.GetForegroundWindow(), IntPtr.Zero));
        if (layout == IntPtr.Zero) return null;
        try
        {
            var culture = CultureInfo.GetCultureInfo(LanguageOf(layout));
            return (layout, culture.ThreeLetterISOLanguageName.ToUpperInvariant(), culture.NativeName);
        }
        catch (CultureNotFoundException)
        {
            return (layout, "?", "?");
        }
    }

    /// <summary>Passa alla tastiera successiva. Lo fa la finestra attiva: Windows lo concede solo a chi è in primo piano.</summary>
    public static void Next()
    {
        var all = Installed();
        if (Read() is not { } current || all.Length < 2) return;
        IntPtr next = all[(Array.IndexOf(all, current.layout) + 1) % all.Length];
        PostMessage(WindowTools.GetForegroundWindow(), WM_INPUTLANGCHANGEREQUEST, IntPtr.Zero, next);
    }
}
