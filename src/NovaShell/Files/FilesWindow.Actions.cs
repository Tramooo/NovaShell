using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using NovaShell.Controls;
using NovaShell.Services;

namespace NovaShell.Files;

// Cosa si fa ai file: tasti, menu, appunti
public sealed partial class FilesWindow
{
    private async void OpenItem(FilePane pane, FileItem item)
    {
        if (item.IsFolder)
        {
            pane.Go(item.Path, Entrance.Deeper);
            return;
        }
        if (item.Extension == ".lnk" && await Launcher.FolderBehind(item.Path) is { } folder)
        {
            pane.Go(folder, Entrance.Deeper);
            return;
        }
        Launcher.Open(item.Path, error => Dispatcher.BeginInvoke(() => pane.Notice(error)));
    }

    private void OpenSelection()
    {
        var chosen = _pane.List.Selection;
        if (chosen.Count == 1) OpenItem(_pane, chosen[0]);
        else if (chosen.Count <= 15) foreach (var item in chosen.Where(i => !i.IsFolder)) OpenItem(_pane, item);
        else _pane.Notice(Lang.T("Sono troppi da aprire insieme", "Too many to open at once"));
    }

    /// <summary>Aspetta che Windows finisca, poi mostra com'è andata e sceglie i file arrivati.</summary>
    private async Task Do(Task<Outcome> work)
    {
        var asked = _pane;
        var outcome = await work;
        if (_closed) return;
        if (outcome.Error != null) (Panes.Contains(asked) ? asked : _pane).Notice(outcome.Error);
        foreach (string path in outcome.Created) FolderSizes.Forget(path);
        foreach (var pane in Panes.ToList())
        {
            if (pane.IsSearching)
            {
                pane.SearchAgain();
                continue;
            }
            var here = outcome.Created.Where(p => FolderViews.Same(Path.GetDirectoryName(p) ?? "", pane.Folder)).ToList();
            await pane.Refresh(here.Count > 0 ? here : null);
        }
    }

    /// <summary>Come <see cref="Do"/>, ma per ciò che Windows rifiuta se un programma tiene aperto il file: in quel caso si dice quale.</summary>
    private async Task DoIfFree(IReadOnlyList<string> paths, Func<IReadOnlyList<string>, Task<Outcome>> work)
    {
        var pane = _pane;
        foreach (var each in Panes) each.ReleaseFiles(); // un video nell'anteprima terrebbe occupato il file
        pane.DismissLock();
        var locked = await Held(paths);
        if (locked != null && locked.Users.Any(u => u.IsUs))
        {
            await Task.Delay(500); // la nostra anteprima ci mette un attimo a lasciarlo
            locked = await Held(paths);
        }
        if (_closed) return;
        if (locked == null || !Panes.Contains(pane))
        {
            async Task<Outcome> Work()
            {
                var outcome = await work(paths);
                foreach (string path in paths) FolderSizes.Forget(path);
                return outcome;
            }
            await Do(Work());
            return;
        }
        var free = paths.Except(locked.Paths).ToList();
        pane.ShowLock(locked.Example, locked.Users, () => _ = DoIfFree(paths, work), free.Count == 0 ? null : () => _ = DoIfFree(free, work));
    }

    /// <summary>Se il disco non risponde non si resta ad aspettare: ci pensa Windows, che mostra l'avanzamento.</summary>
    private static async Task<Locked?> Held(IReadOnlyList<string> paths)
    {
        var check = FileLocks.Check(paths);
        return await Task.WhenAny(check, Task.Delay(3000)) == check ? await check : null;
    }

    private async void ShowUsers(string path)
    {
        var pane = _pane;
        var users = await FileLocks.Who(path);
        if (_closed) return;
        if (users.Count == 0) pane.Notice(Lang.T("Nessun programma lo sta usando", "No program is using it"));
        else pane.ShowLock(path, users, null, null);
    }

    private void CopySelection(bool cut)
    {
        var paths = _pane.List.Selection.Select(i => i.Path).ToList();
        if (paths.Count == 0) return;
        if (!FileClipboard.Set(paths, cut))
        {
            _pane.Notice(Lang.T("Un altro programma sta usando gli appunti: riprova", "Another program is using the clipboard: try again"));
            return;
        }
        foreach (var pane in Panes) pane.List.SetCut(cut ? paths : []);
        CheckClipboard();
        _pane.Notice(cut ? Lang.T($"Da spostare: {paths.Count}", $"To move: {paths.Count}") : Lang.T($"Copiati: {paths.Count}", $"Copied: {paths.Count}"));
    }

    private void Paste()
    {
        var (paths, cut) = FileClipboard.Get();
        if (paths.Count == 0) return;
        if (cut)
        {
            FileClipboard.Clear();
            CheckClipboard();
        }
        Receive(paths, _pane.Folder, cut);
    }

    private void Receive(IReadOnlyList<string> paths, string folder, bool move) =>
        _ = move ? DoIfFree(paths, free => _actions.Move(free, folder)) : Do(_actions.Copy(paths, folder));

    /// <summary>Ciò che è scelto va nella cartella dell'altro riquadro.</summary>
    private void SendToOther(bool move)
    {
        var paths = _pane.List.Selection.Select(i => i.Path).ToList();
        if (Other is not { } other || paths.Count == 0) return;
        if (paths.Any(p => FolderViews.Same(p, other.Folder) || other.Folder.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase)))
            _pane.Notice(Lang.T("Una cartella non può finire dentro a sé stessa", "A folder can't go inside itself"));
        else if (paths.All(p => FolderViews.Same(Path.GetDirectoryName(p) ?? "", other.Folder)))
            _pane.Notice(Lang.T("Di là c'è la stessa cartella", "The other side shows the same folder"));
        else Receive(paths, other.Folder, move);
    }

    private void RenameSelection()
    {
        if (_pane.List.Selection is [var only]) _pane.List.BeginRename(only);
    }

    private void Rename(string path, string name) => _ = DoIfFree([path], _ => _actions.Rename(path, name));

    private void DeleteSelection(bool permanently)
    {
        var paths = _pane.List.Selection.Select(i => i.Path).ToList();
        if (paths.Count > 0) _ = DoIfFree(paths, free => _actions.Delete(free, permanently));
    }

    private async void Undo()
    {
        if (!_actions.CanUndo)
        {
            _pane.Notice(Lang.T("Niente da annullare", "Nothing to undo"));
            return;
        }
        await Do(_actions.Undo());
    }

    private async void Create(Task<Outcome> work)
    {
        var pane = _pane;
        await Do(work);
        if (work.Result.Created.Count == 1 && pane.List.Selection is [var created] && FolderViews.Same(created.Path, work.Result.Created[0])) pane.List.BeginRename(created);
    }

    // ---------- Menu ----------

    private void ShowMenu(bool fromKeyboard = false)
    {
        var chosen = _pane.List.Selection;
        var menu = new ContextMenu();
        void Add(string glyph, string text, Action action, string keys = "")
        {
            var icon = Ui.Icon(glyph, 14);
            icon.Width = 20;
            icon.Margin = new Thickness(0, 0, 12, 0);
            var shortcut = Ui.Text(keys, 11, "SubtleTextBrush");
            shortcut.Margin = new Thickness(28, 0, 0, 0);
            DockPanel.SetDock(shortcut, Dock.Right);
            var item = new MenuItem { Header = new DockPanel { MinWidth = 210, Children = { icon, shortcut, Ui.Text(text) } } };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        void Line() => menu.Items.Add(new Separator());

        if (chosen.Count > 0)
        {
            var only = chosen.Count == 1 ? chosen[0] : null;
            Add("", Lang.T("Apri", "Open"), OpenSelection, Lang.T("Invio", "Enter"));
            if (only is { IsFolder: true })
            {
                Add("", Lang.T("Apri in una nuova finestra", "Open in a new window"), () => _openAnother(only.Path));
                Add("", Lang.T("Apri nel terminale", "Open in Terminal"), () => Launcher.OpenTerminal(only.Path));
                Add("", Lang.T("Aggiungi ai preferiti", "Add to favourites"), () => _views.AddFavourite(only.Path));
            }
            else if (only != null) Add("", Lang.T("Apri con…", "Open with…"), () => Launcher.OpenWith(only.Path));
            if (_pane.IsSearching && only != null) Add("", Lang.T("Vai alla sua cartella", "Go to its folder"), () => _pane.Go(Path.GetDirectoryName(only.Path)!, Entrance.Deeper, only.Path));
            Line();
            Add("", Lang.T("Taglia", "Cut"), () => CopySelection(cut: true), "Ctrl+X");
            Add("", Lang.T("Copia", "Copy"), () => CopySelection(cut: false), "Ctrl+C");
            Add("", Lang.T("Copia percorso", "Copy path"), () => FileClipboard.SetText(string.Join(Environment.NewLine, chosen.Select(i => i.Path))), "Ctrl+Shift+C");
            Line();
            if (only != null) Add("", Lang.T("Rinomina", "Rename"), RenameSelection, "F2");
            Add("", Lang.T("Elimina", "Delete"), () => DeleteSelection(permanently: false), Lang.T("Canc", "Del"));
            Line();
            if (Other != null)
            {
                Add("", Lang.T("Copia nell'altra cartella", "Copy to the other folder"), () => SendToOther(move: false), "F5");
                Add("", Lang.T("Sposta nell'altra cartella", "Move to the other folder"), () => SendToOther(move: true), "F6");
                Line();
            }
            if (only != null) Add("", Lang.T("Chi lo sta usando?", "Who is using it?"), () => ShowUsers(only.Path));
            if (only != null) Add("", Lang.T("Proprietà", "Properties"), () => Launcher.ShowProperties(Handle, only.Path), Lang.T("Alt+Invio", "Alt+Enter"));
        }
        else
        {
            Add("", Lang.T("Nuova cartella", "New folder"), () => Create(_actions.NewFolder(_pane.Folder)), "Ctrl+Shift+N");
            Add("", Lang.T("Nuovo file di testo", "New text file"), () => Create(_actions.NewTextFile(_pane.Folder)));
            if (FileClipboard.HasFiles) Add("", Lang.T("Incolla", "Paste"), Paste, "Ctrl+V");
            Line();
            Add(_pane.CurrentView.Tiles ? "" : "", _pane.CurrentView.Tiles ? Lang.T("Mostra righe", "Show rows") : Lang.T("Mostra miniature", "Show thumbnails"), _pane.ToggleTiles);
            Add("", Lang.T("Usa questa vista dappertutto", "Use this view everywhere"), () =>
            {
                _views.UseEverywhere(_pane.CurrentView);
                _pane.Notice(Lang.T("Ora tutte le cartelle si vedono così", "All folders now look like this"));
            });
            Add(_pane.ShowsHidden ? "" : "", _pane.ShowsHidden ? Lang.T("Nascondi i file nascosti", "Hide hidden files") : Lang.T("Mostra i file nascosti", "Show hidden files"), ToggleHidden, "Ctrl+H");
            Line();
            Add("", Lang.T("Apri nel terminale", "Open in Terminal"), () => Launcher.OpenTerminal(_pane.Folder));
            Add("", Lang.T("Proprietà", "Properties"), () => Launcher.ShowProperties(Handle, _pane.Folder), Lang.T("Alt+Invio", "Alt+Enter"));
        }
        // I risultati di una ricerca stanno in cartelle diverse, e il menu di Windows ne vuole una sola
        var folders = chosen.Select(i => Path.GetDirectoryName(i.Path)!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (folders.Count <= 1)
            Add("", Lang.T("Altre opzioni di Windows", "More Windows options"), () =>
                ShowWindowsMenu(folders.FirstOrDefault() ?? _pane.Folder, chosen.Select(i => i.Path).ToList()));

        menu.Opened += (_, _) =>
        {
            if (VisualTreeHelper.GetChildrenCount(menu) == 0 || VisualTreeHelper.GetChild(menu, 0) is not UIElement body) return;
            var scale = new ScaleTransform();
            body.RenderTransform = scale;
            Motion.To(scale, ScaleTransform.ScaleXProperty, 1, 260, Motion.Pop, from: 0.9);
            Motion.To(scale, ScaleTransform.ScaleYProperty, 1, 260, Motion.Pop, from: 0.8);
            Motion.To(body, OpacityProperty, 1, 120, from: 0);
        };
        menu.PlacementTarget = _pane.List;
        if (fromKeyboard)
        {
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Relative;
            (menu.HorizontalOffset, menu.VerticalOffset) = (90, 80);
        }
        menu.IsOpen = true;
    }

    private async void ShowWindowsMenu(string folder, List<string> paths)
    {
        var pane = _pane;
        pane.SetStatus(Lang.T("Carico le opzioni di Windows…", "Loading the Windows options…"));
        bool rename = await ShellMenu.Show(Handle, folder, paths);
        if (_closed) return;
        pane.ShowCount();
        if (rename) RenameSelection();
        await pane.Refresh(); // dalle sue voci può essere successo di tutto
    }

    private IntPtr Handle => new WindowInteropHelper(this).Handle;

    private void ToggleHidden()
    {
        bool show = !_pane.ShowsHidden;
        foreach (var pane in Panes) pane.ShowsHidden = show;
    }

    // ---------- Tastiera ----------

    /// <summary>Scrivendo nell'elenco si filtra subito.</summary>
    private void OnTyped(object sender, TextCompositionEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox || e.Text.Length == 0 || char.IsControl(e.Text[0]) || e.Text == " ") return;
        e.Handled = true;
        _pane.Type(e.Text);
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var with = Keyboard.Modifiers;
        bool writing = Keyboard.FocusedElement is TextBox { IsReadOnly: false };
        Action? action = (with, key) switch
        {
            (ModifierKeys.Alt, Key.Left) => _pane.GoBack,
            (ModifierKeys.Alt, Key.Right) => _pane.GoForward,
            (ModifierKeys.Alt, Key.Up) => _pane.GoUp,
            (ModifierKeys.Alt, Key.P) => TogglePreview,
            (ModifierKeys.Control, Key.L) => () => _pane.ShowAddress(true),
            (ModifierKeys.Control, Key.F) => _pane.FocusFilter,
            (ModifierKeys.Control, Key.H) => ToggleHidden,
            (ModifierKeys.Control, Key.N) => () => _openAnother(_pane.Folder),
            (ModifierKeys.Control | ModifierKeys.Shift, Key.N) => () => Create(_actions.NewFolder(_pane.Folder)),
            (ModifierKeys.None, Key.F3) => ToggleSplit,
            (ModifierKeys.None or ModifierKeys.Shift, Key.Tab) when Other != null => SwitchPane,
            (ModifierKeys.None, Key.F5) when Other != null && _pane.List.Selection.Count > 0 => () => SendToOther(move: false),
            (ModifierKeys.None, Key.F6) when Other != null => () => SendToOther(move: true),
            (ModifierKeys.None, Key.F5) => () =>
            {
                _side.RefreshDrives();
                foreach (var pane in Panes)
                {
                    FolderSizes.ForgetInside(pane.Folder);
                    _ = pane.Refresh();
                }
            },
            _ when writing => null,
            (ModifierKeys.None, Key.Enter) => OpenSelection,
            (ModifierKeys.Alt, Key.Enter) => () => Launcher.ShowProperties(Handle, _pane.List.Selection is [var only] ? only.Path : _pane.Folder),
            (ModifierKeys.None, Key.Back) => _pane.GoBack,
            (ModifierKeys.None, Key.F2) => RenameSelection,
            (ModifierKeys.None, Key.Delete) => () => DeleteSelection(permanently: false),
            (ModifierKeys.Shift, Key.Delete) => () => DeleteSelection(permanently: true),
            (ModifierKeys.Control, Key.C) when Keyboard.FocusedElement is not TextBox => () => CopySelection(cut: false),
            (ModifierKeys.Control, Key.X) => () => CopySelection(cut: true),
            (ModifierKeys.Control | ModifierKeys.Shift, Key.C) => () => FileClipboard.SetText(string.Join(Environment.NewLine, _pane.List.Selection.Select(i => i.Path))),
            (ModifierKeys.Control, Key.V) => Paste,
            (ModifierKeys.Control, Key.Z) => Undo,
            (ModifierKeys.Control, Key.A) when Keyboard.FocusedElement is not TextBox => _pane.List.SelectAll,
            (ModifierKeys.None, Key.Apps) or (ModifierKeys.Shift, Key.F10) => () => ShowMenu(fromKeyboard: true),
            (ModifierKeys.None, Key.Escape) => () =>
            {
                if (_pane.DismissLock()) return;
                if (_pane.HasFilter) _pane.ClearFilter();
                else _pane.List.ClearSelection();
            },
            _ => null,
        };
        if (action != null)
        {
            e.Handled = true;
            action();
            return;
        }
        if (!writing && with is ModifierKeys.None or ModifierKeys.Shift && Keyboard.FocusedElement is not TextBox)
            e.Handled = _pane.List.OnKey(key, extend: with == ModifierKeys.Shift, e.IsRepeat);
    }
}
