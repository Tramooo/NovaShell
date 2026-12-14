using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace NovaShell.Services;

/// <summary>
/// Quando è Windows ad avviare NovaShell al posto di explorer, qui si avvia explorer dietro:
/// servono il suo desktop e le app di Windows, ma la sua taskbar non si deve vedere.
/// </summary>
public static class ExplorerHost
{
    private const string WinlogonKey = @"Software\Microsoft\Windows NT\CurrentVersion\Winlogon";
    private static readonly string[] Taskbars = ["Shell_TrayWnd", "Shell_SecondaryTrayWnd"];

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? className, string? title);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(IntPtr hWnd, int command);

    private static volatile bool _hiding;

    /// <summary>Il desktop di explorer c'è già.</summary>
    public static bool IsRunning => GetShellWindow() != IntPtr.Zero;

    /// <summary>Senza taskbar e desktop pronti, NovaShell non avrebbe niente a cui appoggiarsi.</summary>
    private static bool IsReady => IsRunning && FindWindowEx(IntPtr.Zero, IntPtr.Zero, Taskbars[0], null) != IntPtr.Zero && DesktopIcons.Exist;

    /// <summary>Avvia explorer come desktop e aspetta che sia pronto.</summary>
    public static async Task<bool> StartAsync(TimeSpan limit)
    {
        var watch = Stopwatch.StartNew();
        var shell = TakeShell();
        try
        {
            Launch();
            while (!IsReady)
            {
                if (watch.Elapsed > limit) return false;
                await Task.Delay(30);
            }
            return true;
        }
        finally
        {
            GiveBack(shell);
        }
    }

    /// <summary>Avvia explorer e basta, quando NovaShell sta per chiudersi.</summary>
    public static void Start()
    {
        var shell = TakeShell();
        try
        {
            Launch();
            for (int i = 0; i < 100 && !IsRunning; i++) Thread.Sleep(100);
        }
        finally
        {
            GiveBack(shell);
        }
    }

    private static void Launch() => Process.Start(new ProcessStartInfo(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { UseShellExecute = false });

    /// <summary>
    /// Explorer carica il desktop solo se è lui la shell dell'utente, altrimenti apre una cartella:
    /// la voce di NovaShell va tolta per il tempo in cui parte.
    /// </summary>
    private static string? TakeShell()
    {
        using var key = Registry.CurrentUser.OpenSubKey(WinlogonKey, writable: true);
        if (key?.GetValue("Shell") is not string shell) return null;
        key.DeleteValue("Shell");
        return shell;
    }

    private static void GiveBack(string? shell)
    {
        if (shell == null) return;
        using var key = Registry.CurrentUser.CreateSubKey(WinlogonKey);
        key.SetValue("Shell", shell);
    }

    /// <summary>Nasconde le taskbar appena compaiono, anche mentre NovaShell è occupata a prepararsi.</summary>
    public static void HideTaskbars()
    {
        _hiding = true;
        new Thread(() =>
        {
            while (_hiding)
            {
                foreach (IntPtr bar in FindTaskbars())
                    if (IsWindowVisible(bar)) ShowWindowAsync(bar, 0);
                Thread.Sleep(5);
            }
        }) { IsBackground = true, Name = "Taskbar nascoste" }.Start();
    }

    public static void StopHiding() => _hiding = false;

    public static void ShowTaskbars()
    {
        _hiding = false;
        foreach (IntPtr bar in FindTaskbars()) ShowWindowAsync(bar, 8);
    }

    private static IEnumerable<IntPtr> FindTaskbars()
    {
        foreach (string name in Taskbars)
            for (IntPtr bar = IntPtr.Zero; (bar = FindWindowEx(IntPtr.Zero, bar, name, null)) != IntPtr.Zero;)
                yield return bar;
    }
}
