using System.Runtime.InteropServices;
using System.Text;
using NovaShell.Services;
using static NovaShell.Services.WindowTools;

namespace NovaShell.Tiling;

/// <summary>Chiamate di Windows sulle finestre degli altri programmi.</summary>
internal static class NativeWindows
{
    public const uint EVENT_FOREGROUND = 0x3, EVENT_MOVESIZESTART = 0xA, EVENT_MOVESIZEEND = 0xB,
                      EVENT_MINIMIZESTART = 0x16, EVENT_MINIMIZEEND = 0x17,
                      EVENT_CREATE = 0x8000, EVENT_SHOW = 0x8002, EVENT_HIDE = 0x8003, EVENT_CLOAKED = 0x8017, EVENT_UNCLOAKED = 0x8018;

    public const int SW_HIDE = 0, SW_MAXIMIZE = 3, SW_SHOWNOACTIVATE = 4, SW_SHOWNA = 8, SW_RESTORE = 9;

    private const int GWL_STYLE = -16, GWL_EXSTYLE = -20;
    private const int WS_CAPTION = 0xC00000, WS_THICKFRAME = 0x40000, WS_MAXIMIZEBOX = 0x10000;
    private const int WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000, WS_EX_NOACTIVATE = 0x8000000;
    private const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOZORDER = 4, SWP_NOACTIVATE = 0x10, SWP_ASYNC = 0x4000;
    private const int DWMWA_TRANSITIONS_FORCEDISABLED = 3, DWMWA_EXTENDED_FRAME_BOUNDS = 9, DWMWA_CLOAKED = 14, DWMWA_BORDER_COLOR = 34;

    public delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hWnd, int obj, int child, uint thread, uint time);
    private delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorPoint { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public PixelRect Monitor, Work; public int Flags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPlacement { public int Length, Flags, Command; public CursorPoint Minimized, Maximized; public PixelRect Normal; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo { public CursorPoint Reserved, MaxSize, MaxPosition, MinTrack, MaxTrack; }

    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint pid, uint thread, uint flags);
    [DllImport("user32.dll")] public static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool ShowWindowAsync(IntPtr hWnd, int command);
    [DllImport("user32.dll")] public static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hWnd, int command);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hWnd, int flags);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int index);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder text, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int max);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out PixelRect rect);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out CursorPoint point);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr hWnd, int msg, IntPtr wParam, ref MinMaxInfo info, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(long point, uint flags);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern bool GetWindowDisplayAffinity(IntPtr hWnd, out uint affinity);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern bool GetLayeredWindowAttributes(IntPtr hWnd, out uint key, out byte alpha, out uint flags);
    [DllImport("user32.dll")] private static extern bool SetWindowPlacement(IntPtr hWnd, ref WindowPlacement placement);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, byte[] inputs, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hWnd, int attribute, out PixelRect value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hWnd, int attribute, out int value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hWnd, int attribute, ref uint value, int size);

    [DllImport("dwmapi.dll")] private static extern int DwmFlush();

    /// <summary>Aspetta il prossimo fotogramma.</summary>
    public static void WaitForFrame()
    {
        if (DwmFlush() != 0) Thread.Sleep(8);
    }

    public static IntPtr Listen(uint min, uint max, WinEventProc proc) =>
        SetWinEventHook(min, max, IntPtr.Zero, proc, 0, 0, 2); // 2 = ignora le finestre di NovaShell

    public static List<IntPtr> AllVisible() => All().Where(IsWindowVisible).ToList();

    /// <summary>Anche quelle nascoste, dalla più vicina alla più lontana.</summary>
    public static List<IntPtr> All()
    {
        var result = new List<IntPtr>();
        EnumWindows((h, _) =>
        {
            result.Add(h);
            return true;
        }, IntPtr.Zero);
        return result;
    }

    public static uint ProcessOf(IntPtr h)
    {
        GetWindowThreadProcessId(h, out uint pid);
        return pid;
    }

    public static bool IsCloaked(IntPtr h) => DwmGetWindowAttribute(h, DWMWA_CLOAKED, out int value, 4) == 0 && value != 0;

    private static string ClassOf(IntPtr h)
    {
        var name = new StringBuilder(128);
        GetClassName(h, name, name.Capacity);
        return name.ToString();
    }

    /// <summary>
    /// Nome del processo. Le app dello Store stanno dentro una finestra di Windows e il loro processo vi entra dopo mezzo secondo:
    /// per loro è l'identificativo, che c'è da subito.
    /// </summary>
    public static string AppOf(IntPtr h)
    {
        if (ClassOf(h) == "ApplicationFrameWindow") return ManagedShell.Common.Helpers.ShellHelper.GetAppUserModelIdPropertyForHandle(h) ?? "";
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById((int)ProcessOf(h));
            return process.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return ""; // chiuso nel frattempo
        }
    }

    public static string TitleOf(IntPtr h)
    {
        var title = new StringBuilder(256);
        GetWindowText(h, title, title.Capacity);
        return title.ToString();
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(int access, bool inherit, uint pid);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetApplicationUserModelId(IntPtr process, ref int length, StringBuilder id);

    /// <summary>L'identificativo con cui Windows la abbina a un'app del menu Start: della finestra o, se non ne ha uno, del suo processo. Può essere vuoto.</summary>
    public static string IdOf(IntPtr h)
    {
        if (ManagedShell.Common.Helpers.ShellHelper.GetAppUserModelIdPropertyForHandle(h) is { Length: > 0 } own) return own;
        IntPtr process = OpenProcess(0x1000, false, ProcessOf(h)); // 0x1000 = solo le informazioni di base
        if (process == IntPtr.Zero) return "";
        int length = 256;
        var id = new StringBuilder(length);
        bool found = GetApplicationUserModelId(process, ref length, id) == 0;
        CloseHandle(process);
        return found ? id.ToString() : "";
    }

    /// <summary>Il file del programma; null se non si può leggere.</summary>
    public static string? PathOf(IntPtr h)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById((int)ProcessOf(h));
            return process.MainModule?.FileName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    /// <summary>Il nome che si legge: quello dichiarato dal programma o, per le app dello Store, il titolo della finestra.</summary>
    public static string NameOf(IntPtr h, string app)
    {
        if (app == "NovaShell") return Lang.T("File", "Files"); // delle finestre di NovaShell si gestiscono solo quelle dell'esplora file
        try
        {
            if (ClassOf(h) == "ApplicationFrameWindow")
            {
                return TitleOf(h) is { Length: > 0 } title ? title : app;
            }
            using var process = System.Diagnostics.Process.GetProcessById((int)ProcessOf(h));
            string name = process.MainModule?.FileVersionInfo.FileDescription?.Trim() ?? "";
            return name.Length == 0 || name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? app : name;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return app;
        }
    }

    /// <summary>Finestra principale di un programma, di quelle che compaiono nella barra.</summary>
    public static bool IsAppWindow(IntPtr h)
    {
        int style = GetWindowLong(h, GWL_STYLE), ex = GetWindowLong(h, GWL_EXSTYLE);
        if ((style & WS_CAPTION) != WS_CAPTION || (ex & WS_EX_TOOLWINDOW) != 0) return false;
        if ((ex & WS_EX_NOACTIVATE) != 0 && (ex & WS_EX_APPWINDOW) == 0) return false;
        if (GetWindow(h, 4) != IntPtr.Zero || ProcessOf(h) == Environment.ProcessId || (IsCloaked(h) && !Arrival.Is(h))) return false;

        return ClassOf(h) is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
            or "Windows.UI.Core.CoreWindow" or "XamlExplorerHostIslandWindow" or "PseudoConsoleWindow");
    }

    /// <summary>Le finestre a dimensione fissa restano libere.</summary>
    public static bool IsResizable(IntPtr h) =>
        (GetWindowLong(h, GWL_STYLE) & (WS_THICKFRAME | WS_MAXIMIZEBOX)) == (WS_THICKFRAME | WS_MAXIMIZEBOX);

    /// <summary>
    /// La scelta dell'account di Chrome e simili. Si può ridimensionare, ma si comporta come un dialogo: sparisce appena si apre
    /// la finestra vera, che altrimenti per un attimo le farebbe posto accanto.
    /// </summary>
    public static bool IsProfilePicker(IntPtr h) =>
        ClassOf(h) == "Chrome_WidgetWin_1"
        && ManagedShell.Common.Helpers.ShellHelper.GetAppUserModelIdPropertyForHandle(h)?.EndsWith(".SystemProfile", StringComparison.Ordinal) == true;

    public static bool IsTopmost(IntPtr h) => (GetWindowLong(h, GWL_EXSTYLE) & 8) != 0;

    public static bool IsDesktop(IntPtr h) => ClassOf(h) is "Progman" or "WorkerW";

    public static IntPtr MonitorOf(IntPtr h) => MonitorFromWindow(h, 2);

    public static IntPtr MonitorOfCursor()
    {
        var (x, y) = Cursor();
        return MonitorFromPoint((long)y << 32 | (uint)x, 2);
    }

    public static int MonitorCount() => GetSystemMetrics(80);

    /// <summary>Occupa tutto lo schermo senza barra del titolo: un video, un gioco, il browser con F11.</summary>
    public static bool IsFullScreen(IntPtr h)
    {
        if ((GetWindowLong(h, GWL_STYLE) & WS_CAPTION) == WS_CAPTION || ClassOf(h) is "Progman" or "WorkerW") return false; // non il desktop
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return GetWindowRect(h, out var r) && GetMonitorInfo(MonitorFromWindow(h, 2), ref info)
               && r.Left <= info.Monitor.Left && r.Top <= info.Monitor.Top && r.Right >= info.Monitor.Right && r.Bottom >= info.Monitor.Bottom;
    }

    /// <summary>Falso per i programmi avviati come amministratore: Windows non permette di spostarli.</summary>
    public static bool CanControl(IntPtr h) =>
        SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNC);

    /// <summary>La finestra principale a cui appartiene un dialogo; sé stessa se non è un dialogo.</summary>
    public static IntPtr OwnerOf(IntPtr h) => GetAncestor(h, 3);

    /// <summary>
    /// Le finestre di dialogo in vista, per finestra a cui appartengono. Passa in rassegna tutte quelle di Windows:
    /// per un gruppo si chiede una volta sola. Non quella tecnica del Terminale: a nasconderla, lui si riduce a icona.
    /// </summary>
    public static ILookup<IntPtr, IntPtr> VisibleDialogs() =>
        AllVisible().Select(h => (h, owner: OwnerOf(h))).Where(x => x.owner != x.h && ClassOf(x.h) != "PseudoConsoleWindow").ToLookup(x => x.owner, x => x.h);

    /// <summary>Rettangolo che si vede, senza il bordo invisibile che Windows mette intorno alle finestre.</summary>
    public static PixelRect VisibleRect(IntPtr h) =>
        DwmGetWindowAttribute(h, DWMWA_EXTENDED_FRAME_BOUNDS, out PixelRect rect, 16) == 0 ? rect : default;

    /// <summary>Rettangolo da dare a Windows perché la parte visibile occupi quello richiesto.</summary>
    /// <param name="measure">Falso mentre la finestra si muove: le due misure non sarebbero dello stesso istante.</param>
    public static PixelRect RectFor(IntPtr h, PixelRect target, ref PixelRect margins, bool measure)
    {
        if (measure && IsWindowVisible(h) && !IsIconic(h) && (!IsCloaked(h) || Arrival.Is(h)))
        {
            var full = FullRect(h);
            var seen = VisibleRect(h);
            margins = new PixelRect
            {
                Left = Margin(seen.Left - full.Left), Top = Margin(seen.Top - full.Top),
                Right = Margin(full.Right - seen.Right), Bottom = Margin(full.Bottom - seen.Bottom),
            };
        }
        return new PixelRect
        {
            Left = target.Left - margins.Left, Top = target.Top - margins.Top,
            Right = target.Right + margins.Right, Bottom = target.Bottom + margins.Bottom,
        };
    }

    /// <summary>La misura più piccola che la finestra dichiara di accettare, bordi invisibili compresi.</summary>
    public static (int width, int height) MinSize(IntPtr h)
    {
        // Gli stessi valori che manda Windows: i programmi WPF se li ricordano, e con degli zeri si disegnerebbero alla misura minima
        CursorPoint Metric(int x, int y) => new() { X = GetSystemMetrics(x), Y = GetSystemMetrics(y) };
        var info = new MinMaxInfo { MaxSize = Metric(0, 1), MinTrack = Metric(34, 35), MaxTrack = Metric(59, 60) };
        // 0x24 = WM_GETMINMAXINFO; 2 = non aspetta un programma bloccato
        return SendMessageTimeout(h, 0x24, IntPtr.Zero, ref info, 2, 60, out _) == IntPtr.Zero ? (0, 0) : (info.MinTrack.X, info.MinTrack.Y);
    }

    public static PixelRect FullRect(IntPtr h) => GetWindowRect(h, out var rect) ? rect : default;

    public static void SetRect(IntPtr h, PixelRect r)
    {
        if (!IsIconic(h) || IsWindowVisible(h))
        {
            SetWindowPos(h, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height, SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNC);
            Arrival.Placed(h, r);
            return;
        }
        // Nascosta e a icona (qualche programma ci si mette da solo): le si cambia il posto in cui tornerà.
        // Windows lo vuole rispetto allo spazio lasciato libero dalle barre
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        GetMonitorInfo(MonitorFromPoint((long)((r.Top + r.Bottom) / 2) << 32 | (uint)((r.Left + r.Right) / 2), 2), ref info);
        int x = info.Work.Left - info.Monitor.Left, y = info.Work.Top - info.Monitor.Top;
        var placement = new WindowPlacement
        {
            Length = Marshal.SizeOf<WindowPlacement>(), Flags = 4, Command = SW_HIDE, // 4 = non aspetta il programma
            Normal = new PixelRect { Left = r.Left - x, Top = r.Top - y, Right = r.Right - x, Bottom = r.Bottom - y },
        };
        SetWindowPlacement(h, ref placement);
    }

    /// <summary>La mette subito sotto un'altra senza attivarla; con zero, davanti a tutte.</summary>
    public static void PlaceBehind(IntPtr h, IntPtr above) =>
        SetWindowPos(h, above, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_ASYNC);

    /// <summary>La trasparenza data a tutta la finestra, per esempio all'ombra di NovaShell: le copie di Windows non ne tengono conto.</summary>
    public static double OpacityOf(IntPtr h) =>
        GetLayeredWindowAttributes(h, out _, out byte alpha, out uint flags) && (flags & 2) != 0 ? alpha / 255.0 : 1;

    /// <summary>Finestra che chiede di non essere ripresa: la sua copia sarebbe nera.</summary>
    public static bool IsProtected(IntPtr h) => GetWindowDisplayAffinity(h, out uint affinity) && affinity != 0;

    private static int Margin(int value) => value is >= 0 and <= 30 ? value : 0;

    public static (int x, int y) Cursor()
    {
        GetCursorPos(out var p);
        return (p.X, p.Y);
    }

    public static void Close(IntPtr h) => PostMessage(h, 0x112, 0xF060, IntPtr.Zero); // come la X della finestra

    /// <summary>Windows concede il primo piano solo a chi ha ricevuto l'ultimo input: se ne invia uno vuoto.</summary>
    public static void Focus(IntPtr h)
    {
        SendInput(1, new byte[40], 40); // INPUT di tipo mouse, senza movimento
        SetForegroundWindow(h);
    }

    /// <summary>
    /// La nasconde di colpo. Windows altrimenti la fa sfumare per un paio di decimi, quando risulta già nascosta:
    /// cambiando workspace si rivedrebbe per un attimo quella di prima.
    /// </summary>
    /// <param name="fade">Lasciale l'animazione.</param>
    public static void Hide(IntPtr h, bool fade = false)
    {
        SetTransitions(h, fade);
        ShowWindowAsync(h, SW_HIDE);
    }

    /// <summary>La mostra di nuovo, con le sue animazioni.</summary>
    public static void Show(IntPtr h, int command = SW_SHOWNA)
    {
        SetTransitions(h, true);
        ShowWindowAsync(h, command);
    }

    private static void SetTransitions(IntPtr h, bool enabled)
    {
        uint disabled = enabled ? 0u : 1u;
        DwmSetWindowAttribute(h, DWMWA_TRANSITIONS_FORCEDISABLED, ref disabled, 4);
    }

    /// <summary>Colore del bordo sottile di Windows 11; null per quello normale.</summary>
    public static void SetBorder(IntPtr h, System.Windows.Media.Color? color)
    {
        uint value = color is { } c ? (uint)(c.B << 16 | c.G << 8 | c.R) : 0xFFFFFFFF;
        DwmSetWindowAttribute(h, DWMWA_BORDER_COLOR, ref value, 4);
    }
}
