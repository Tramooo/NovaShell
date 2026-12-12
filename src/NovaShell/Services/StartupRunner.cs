using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace NovaShell.Services;

/// <summary>
/// Avvia i programmi di "Esecuzione automatica", come farebbe explorer.
/// Rispetta le voci disattivate da Gestione attività (chiavi StartupApproved).
/// Va usato solo in modalità shell: con explorer attivo li avvia già lui.
/// </summary>
public static class StartupRunner
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunOnceKey = @"Software\Microsoft\Windows\CurrentVersion\RunOnce";
    private const string Wow64RunKey = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedBase = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    // Gli atomi globali durano quanto la sessione utente: dicono se i programmi sono già partiti.
    private const string DoneAtom = "NovaShell.StartupDone";

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern ushort GlobalFindAtom(string name);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern ushort GlobalAddAtom(string name);

    public static void RunAll()
    {
        // Se NovaShell viene riavviata senza uscire dall'account, non li lancia due volte
        if (GlobalFindAtom(DoneAtom) != 0) return;
        GlobalAddAtom(DoneAtom);

        try
        {
            RunRegistry(Registry.LocalMachine, RunKey, "Run", deleteAfterRun: false);
            RunRegistry(Registry.LocalMachine, Wow64RunKey, "Run32", deleteAfterRun: false);
            RunRegistry(Registry.CurrentUser, RunKey, "Run", deleteAfterRun: false);
            // RunOnce: solo dell'utente, perché per cancellare quelle di sistema servono i permessi di amministratore
            RunRegistry(Registry.CurrentUser, RunOnceKey, null, deleteAfterRun: true);

            RunFolder(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), Registry.LocalMachine);
            RunFolder(Environment.GetFolderPath(Environment.SpecialFolder.Startup), Registry.CurrentUser);
        }
        catch (Exception ex)
        {
            App.Log("Errore durante l'avvio automatico", ex);
        }
    }

    private static void RunRegistry(RegistryKey root, string keyPath, string? approvedSubKey, bool deleteAfterRun)
    {
        using var key = root.OpenSubKey(keyPath, writable: deleteAfterRun);
        if (key == null) return;

        foreach (string valueName in key.GetValueNames())
        {
            if (key.GetValue(valueName) is not string command || string.IsNullOrWhiteSpace(command)) continue;
            if (approvedSubKey != null && IsDisabled(root, approvedSubKey, valueName)) continue;

            if (deleteAfterRun)
            {
                try { key.DeleteValue(valueName); } catch { /* ignorato */ }
            }
            RunCommand(command, valueName);
        }
    }

    private static void RunFolder(string folder, RegistryKey approvedRoot)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;

        foreach (string file in Directory.EnumerateFiles(folder))
        {
            string name = Path.GetFileName(file);
            if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
            if (IsDisabled(approvedRoot, "StartupFolder", name)) continue;

            try
            {
                Process.Start(new ProcessStartInfo(file) { UseShellExecute = true, WorkingDirectory = folder });
                App.Log($"Avvio automatico: {name}");
            }
            catch (Exception ex)
            {
                App.Log($"Avvio automatico non riuscito: {name}", ex);
            }
        }
    }

    /// <summary>
    /// Gestione attività salva lo stato in StartupApproved: il primo byte è pari se attivo
    /// (0x02, 0x06) e dispari se disattivato (0x03).
    /// </summary>
    private static bool IsDisabled(RegistryKey root, string approvedSubKey, string valueName)
    {
        using var key = root.OpenSubKey(ApprovedBase + approvedSubKey);
        return key?.GetValue(valueName) is byte[] { Length: > 0 } data && (data[0] & 1) == 1;
    }

    private static void RunCommand(string command, string label)
    {
        try
        {
            var (file, args) = SplitCommand(Environment.ExpandEnvironmentVariables(command.Trim()));
            Process.Start(new ProcessStartInfo(file, args)
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(file) ?? string.Empty,
            });
            App.Log($"Avvio automatico: {label}");
        }
        catch (Exception ex)
        {
            App.Log($"Avvio automatico non riuscito: {label} ({command})", ex);
        }
    }

    /// <summary>Separa eseguibile e argomenti, con o senza virgolette.</summary>
    internal static (string file, string args) SplitCommand(string command)
    {
        if (command.StartsWith('"'))
        {
            int end = command.IndexOf('"', 1);
            if (end > 0)
                return (command[1..end], command[(end + 1)..].Trim());
        }

        // Senza virgolette: il percorso può contenere spazi, quindi cerchiamo la fine dell'eseguibile.
        foreach (string ext in new[] { ".exe", ".bat", ".cmd", ".com" })
        {
            int idx = command.IndexOf(ext + " ", StringComparison.OrdinalIgnoreCase);
            if (idx > 0)
                return (command[..(idx + ext.Length)], command[(idx + ext.Length)..].Trim());
            if (command.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                return (command, string.Empty);
        }

        int space = command.IndexOf(' ');
        return space > 0 ? (command[..space], command[(space + 1)..]) : (command, string.Empty);
    }
}
