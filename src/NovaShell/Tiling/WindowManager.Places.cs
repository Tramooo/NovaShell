using System.IO;
using System.Text.Json;
using NovaShell.Services;
using static NovaShell.Tiling.NativeWindows;

namespace NovaShell.Tiling;

// Dove stanno le finestre: se NovaShell si riavvia, quelle ancora aperte tornano nel loro workspace e nel loro riquadro
public sealed partial class WindowManager
{
    private static string PlacesFile => Path.Combine(App.DataFolder, "workspace.json");

    private bool _moved; // qualcosa è cambiato dall'ultimo salvataggio
    private string _saved = "";

    private void SavePlaces()
    {
        if (!_moved) return;
        _moved = false;
        try
        {
            string text = JsonSerializer.Serialize(new SavedPlaces(_active?.Name ?? "", _screens.Select(Save).ToList()));
            if (text == _saved) return;
            // Scrive a parte e poi sostituisce: un'interruzione non lascia un file a metà
            File.WriteAllText(PlacesFile + ".tmp", text);
            File.Move(PlacesFile + ".tmp", PlacesFile, overwrite: true);
            _saved = text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Log("Posto delle finestre non salvato", ex);
        }
    }

    private SavedScreen Save(ScreenSpace screen) => new(screen.Name, screen.Current, Enumerable.Range(0, Aside + 1).Select(i =>
    {
        var tree = screen.Trees[i];
        return new SavedWorkspace(screen.Layouts[i], tree.Save(Save), On(screen, i).Where(w => tree.Find(w) == null).Select(Save).ToList(),
            screen.LastFocused[i]?.Handle.ToInt64() ?? 0);
    }).ToList());

    private static SavedWindow Save(ManagedWindow w)
    {
        w.App ??= AppOf(w.Handle);
        return new SavedWindow(w.Handle.ToInt64(), ProcessOf(w.Handle), w.App, w.IsMinimized,
            [w.Margins.Left, w.Margins.Top, w.Margins.Right, w.Margins.Bottom], w.MinWidth, w.MinHeight);
    }

    /// <summary>Riprende le finestre dov'erano, ancora senza mostrarle o nasconderle.</summary>
    /// <returns>Le finestre ritrovate e i loro dialoghi.</returns>
    private HashSet<IntPtr> RestorePlaces()
    {
        var found = new HashSet<IntPtr>();
        try
        {
            if (!File.Exists(PlacesFile) || JsonSerializer.Deserialize<SavedPlaces>(File.ReadAllText(PlacesFile)) is not { } places) return found;
            var hidden = Leftovers();
            foreach (var saved in places.Screens)
            {
                if (_screens.FirstOrDefault(s => s.Name == saved.Name) is not { } screen || saved.Workspaces.Count != Aside + 1) continue;
                int before = found.Count;
                for (int i = 0; i <= Aside; i++)
                {
                    var (workspace, number) = (saved.Workspaces[i], i);
                    ManagedWindow? Find(SavedWindow w) => Adopt(w, screen, number, number == saved.Current, hidden, found);
                    screen.Trees[i].Restore(workspace.Tree, Find);
                    foreach (var free in workspace.Free) Find(free);
                    screen.LastFocused[i] = _windows.GetValueOrDefault(new IntPtr(workspace.Focused)) is { } last && last.Screen == screen && last.Workspace == i ? last : null;
                }
                if (found.Count == before) continue; // per esempio dopo aver riavviato il PC: si comincia da capo
                screen.Current = Math.Clamp(saved.Current, 0, WorkspaceCount - 1);
                for (int i = 0; i <= Aside; i++) screen.Layouts[i] = saved.Workspaces[i].Layout;
                if (screen.Name == places.Active) _active = screen;
            }
        }
        catch (Exception ex)
        {
            App.Log("Posto delle finestre non ripreso", ex); // quelle non riprese vanno nel workspace in uso, come quelle nuove
        }
        return found;
    }

    /// <param name="hidden">Quelle rimaste nascoste da una chiusura improvvisa.</param>
    /// <returns>Null se la finestra non c'è più, o se il suo programma l'ha chiusa nel tray.</returns>
    private ManagedWindow? Adopt(SavedWindow saved, ScreenSpace screen, int workspace, bool current, IReadOnlyCollection<IntPtr> hidden, HashSet<IntPtr> found)
    {
        var h = new IntPtr(saved.Handle);
        bool visible = IsWindowVisible(h);
        if (_windows.ContainsKey(h) || !IsWindow(h) || ProcessOf(h) != saved.Process || AppOf(h) != saved.App || saved.Margins.Length != 4
            || (!visible && !hidden.Contains(h)) || !IsAppWindow(h) || !CanControl(h)) return null;

        var window = new ManagedWindow(h)
        {
            Screen = screen, Workspace = workspace, App = saved.App, IsShown = visible, ChangedAt = Environment.TickCount64,
            // Qualche programma, nascosto, si riduce a icona da solo: per le finestre che non si vedevano conta com'erano
            IsMinimized = visible && current ? IsIconic(h) : saved.Minimized,
            Margins = new WindowTools.PixelRect { Left = saved.Margins[0], Top = saved.Margins[1], Right = saved.Margins[2], Bottom = saved.Margins[3] },
            MinWidth = saved.MinWidth, MinHeight = saved.MinHeight,
        };
        window.HiddenDialogs.AddRange(hidden.Where(d => d != h && OwnerOf(d) == h));
        _windows[h] = window;
        found.Add(h);
        found.UnionWith(window.HiddenDialogs);
        return window;
    }

    /// <summary>Mostra le finestre riprese dei workspace in uso e nasconde le altre.</summary>
    private void ShowRestored()
    {
        Arrange(); // prima di mostrarle, così appaiono già al loro posto
        foreach (var window in _windows.Values.Where(w => !w.IsShown && IsHere(w.Screen, w.Workspace)).ToList()) SetShown(window, true);
        // Prima di nascondere le altre: se fosse attiva una di quelle, Windows passerebbe il fuoco a una qualsiasi
        IntPtr foreground = WindowTools.GetForegroundWindow();
        bool stays = _windows.TryGetValue(foreground, out var active) ? IsHere(active.Screen, active.Workspace) : IsAppWindow(foreground);
        if (!stays) FocusCurrent(ActiveScreen);
        HideAll(_windows.Values.Where(w => w.IsShown && !IsHere(w.Screen, w.Workspace)).ToList());
        SaveHidden();
    }
}
