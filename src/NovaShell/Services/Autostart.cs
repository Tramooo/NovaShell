using Microsoft.Win32;

namespace NovaShell.Services;

/// <summary>Avvio con Windows, solo per l'utente corrente.</summary>
public static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string WinlogonKey = @"Software\Microsoft\Windows NT\CurrentVersion\Winlogon";
    private const string Name = "NovaShell";

    public static bool IsOn
    {
        get
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKey);
            using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey);
            // Gestione attività segna le voci disattivate con un primo byte dispari
            bool disabled = approved?.GetValue(Name) is byte[] { Length: > 0 } state && (state[0] & 1) == 1;
            return run?.GetValue(Name) != null && !disabled;
        }
    }

    public static void Set(bool on)
    {
        try
        {
            using var run = Registry.CurrentUser.CreateSubKey(RunKey);
            if (on) run.SetValue(Name, $"\"{Environment.ProcessPath}\"");
            else run.DeleteValue(Name, throwOnMissingValue: false);

            using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: true);
            approved?.DeleteValue(Name, throwOnMissingValue: false);
        }
        catch (Exception ex)
        {
            App.Log("Avvio con Windows non modificato", ex);
        }
    }

    /// <summary>Toglie NovaShell dall'avvio, anche quando ha preso il posto di explorer.</summary>
    public static void RemoveAll()
    {
        Set(false);
        try
        {
            using var winlogon = Registry.CurrentUser.OpenSubKey(WinlogonKey, writable: true);
            if (winlogon?.GetValue("Shell") is string shell && shell.Contains("NovaShell", StringComparison.OrdinalIgnoreCase))
                winlogon.DeleteValue("Shell");
        }
        catch (Exception ex)
        {
            App.Log("Explorer non ripristinato come shell", ex);
        }
    }
}
