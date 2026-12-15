using System.IO;
using NovaShell.Services;
using static NovaShell.Tiling.NativeWindows;

namespace NovaShell.Tiling;

// Finestre nascoste: il loro elenco è su file, così si recuperano dopo un crash
public sealed partial class WindowManager
{
    /// <param name="fade">Spariscono con l'animazione di Windows invece che di colpo.</param>
    private static void HideAll(IReadOnlyCollection<ManagedWindow> windows, bool fade = false)
    {
        if (windows.Count == 0) return;
        var dialogs = VisibleDialogs();
        foreach (var window in windows) SetShown(window, false, fade, dialogs);
    }

    /// <param name="dialogs">Quelle già in vista, se chi chiama le ha cercate.</param>
    private static void SetShown(ManagedWindow window, bool shown, bool fade = false, ILookup<IntPtr, IntPtr>? dialogs = null)
    {
        window.Reappearance = shown && !window.IsMinimized
            ? $"nascosta per {Environment.TickCount64 - window.ChangedAt} ms, già a icona: {IsIconic(window.Handle)}" : null;
        window.ChangedAt = Environment.TickCount64;
        window.IsShown = shown;
        if (shown)
        {
            // Qualche programma, nascosto, si riduce a icona da solo: così torna com'era
            NativeWindows.Show(window.Handle, IsIconic(window.Handle) && !window.IsMinimized ? SW_SHOWNOACTIVATE : SW_SHOWNA);
            foreach (IntPtr dialog in window.HiddenDialogs) NativeWindows.Show(dialog);
            window.HiddenDialogs.Clear();
        }
        else
        {
            foreach (IntPtr dialog in (dialogs ?? VisibleDialogs())[window.Handle])
            {
                if (!window.HiddenDialogs.Contains(dialog)) window.HiddenDialogs.Add(dialog);
                Hide(dialog, fade);
            }
            Hide(window.Handle, fade);
        }
    }

    private void SaveHidden()
    {
        if (_hooks.Count == 0) return; // non ancora partita: l'elenco è quello di una chiusura improvvisa, e va prima recuperato
        try
        {
            var hidden = _windows.Values.Where(w => !w.IsShown).SelectMany(w => w.HiddenDialogs.Append(w.Handle));
            File.WriteAllLines(HiddenFile, hidden.Select(h => $"{h} {ProcessOf(h)}"));
        }
        catch (IOException ex)
        {
            App.Log("Elenco delle finestre nascoste non salvato", ex);
        }
    }

    /// <summary>Le finestre rimaste nascoste da una chiusura improvvisa, se ci sono ancora.</summary>
    private static List<IntPtr> Leftovers()
    {
        var result = new List<IntPtr>();
        if (!File.Exists(HiddenFile)) return result;
        foreach (string line in File.ReadAllLines(HiddenFile))
        {
            // Il processo evita di mostrare una finestra nuova che ha riusato lo stesso numero
            var parts = line.Split(' ');
            if (parts.Length == 2 && long.TryParse(parts[0], out long h) && ProcessOf(new IntPtr(h)).ToString() == parts[1]) result.Add(new IntPtr(h));
        }
        return result;
    }

    /// <summary>Riporta in vista le finestre rimaste nascoste se NovaShell è stata chiusa di colpo.</summary>
    /// <param name="except">Quelle già riprese nel loro workspace: l'elenco su file serve ancora a loro.</param>
    public static void ShowLeftovers(IReadOnlySet<IntPtr>? except = null)
    {
        try
        {
            foreach (IntPtr h in Leftovers())
                if (except?.Contains(h) != true) NativeWindows.Show(h);
            if (except is not { Count: > 0 }) File.Delete(HiddenFile);
        }
        catch (Exception ex)
        {
            App.Log("Finestre nascoste non recuperate", ex);
        }
    }
}
