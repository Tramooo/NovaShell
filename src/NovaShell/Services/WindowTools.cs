using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace NovaShell.Services;

/// <summary>Posizione in pixel fisici e stili delle finestre decorative (sfondo, angoli).</summary>
public static class WindowTools
{
    [StructLayout(LayoutKind.Sequential)]
    public struct PixelRect
    {
        public int Left, Top, Right, Bottom;
        public readonly int Width => Right - Left;
        public readonly int Height => Bottom - Top;
    }

    public static readonly IntPtr Topmost = new(-1);
    public static readonly IntPtr Bottom = new(1);

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
    private const uint SWP_NOACTIVATE = 0x10, SWP_NOZORDER = 0x4;
    private const int WM_WINDOWPOSCHANGING = 0x46;

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPos
    {
        public IntPtr Handle, InsertAfter;
        public int X, Y, Width, Height;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int index);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int index, int value);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out PixelRect rect);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    private delegate bool EnumProc(IntPtr hWnd, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool EnumThreadWindows(uint thread, EnumProc callback, IntPtr param);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hWnd, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    /// <summary>
    /// Le finestre visibili di NovaShell. Quelle nascoste no: WPF ne usa una come proprietaria
    /// di ogni finestra fuori dalla taskbar, e quello che si fa a lei vale anche per l'altra.
    /// </summary>
    public static List<IntPtr> OwnWindows()
    {
        var windows = new List<IntPtr>();
        EnumThreadWindows(GetCurrentThreadId(), (window, _) => { if (IsWindowVisible(window)) windows.Add(window); return true; }, IntPtr.Zero);
        return windows;
    }

    /// <summary>La finestra c'è e si disegna, ma Windows non la mostra.</summary>
    public static void Cloak(IntPtr window, bool on)
    {
        const int DWMWA_CLOAK = 13;
        int value = on ? 1 : 0;
        DwmSetWindowAttribute(window, DWMWA_CLOAK, ref value, sizeof(int));
    }

    public static IntPtr HandleOf(Window window) => new WindowInteropHelper(window).EnsureHandle();

    public static PixelRect RectOf(Window window)
    {
        GetWindowRect(HandleOf(window), out var rect);
        return rect;
    }

    /// <summary>Una finestra decorativa sta per comparire: all'avvio serve a tenerla nascosta da subito.</summary>
    public static Action<IntPtr>? Appearing;

    /// <summary>Niente attivazione né Alt+Tab; con clickThrough i clic passano alla finestra sotto.</summary>
    public static void MakeDecorative(Window window, bool clickThrough)
    {
        IntPtr handle = HandleOf(window);
        int style = GetWindowLong(handle, GWL_EXSTYLE) | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
        if (clickThrough) style |= WS_EX_TRANSPARENT;
        SetWindowLong(handle, GWL_EXSTYLE, style);
        Appearing?.Invoke(handle);
    }

    /// <summary>La finestra può ricevere il focus, ma non compare in Alt+Tab.</summary>
    public static void HideFromAltTab(Window window)
    {
        IntPtr handle = HandleOf(window);
        SetWindowLong(handle, GWL_EXSTYLE, GetWindowLong(handle, GWL_EXSTYLE) | WS_EX_TOOLWINDOW);
    }

    /// <summary>La finestra resta dietro a tutte le altre, qualunque cosa succeda.</summary>
    public static void KeepAtBottom(Window window) => HwndSource.FromHwnd(HandleOf(window))!.AddHook(StayAtBottom);

    private static IntPtr StayAtBottom(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_WINDOWPOSCHANGING)
        {
            var pos = Marshal.PtrToStructure<WindowPos>(lParam);
            pos.InsertAfter = Bottom;
            pos.Flags &= ~SWP_NOZORDER;
            Marshal.StructureToPtr(pos, lParam, false);
        }
        return IntPtr.Zero;
    }

    /// <summary>Aspetta che Windows abbia ridisegnato lo schermo.</summary>
    public static void WaitForScreen()
    {
        DwmFlush();
        DwmFlush();
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();

    public static void Place(Window window, IntPtr after, int x, int y, int width, int height) =>
        SetWindowPos(HandleOf(window), after, x, y, width, height, SWP_NOACTIVATE);
}
