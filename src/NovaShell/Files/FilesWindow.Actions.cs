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
    private async void OpenItem(FileItem item)
    {
        if (item.IsFolder)
        {
            Go(item.Path, Entrance.Deeper);
            return;
        }
        if (item.Extension == ".lnk" && await Launcher.FolderBehind(item.Path) is { } folder)
        {
            Go(folder, Entrance.Deeper);
            return;
        }
        Launcher.Open(item.Path, error => Dispatcher.BeginInvoke(() => Notice(error)));
    }

    private void OpenSelection()
    {
        var chosen = _list.Selection;
        if (chosen.Count == 1) OpenItem(chosen[0]);
        else if (chosen.Count <= 15) foreach (var item in chosen.Where(i => !i.IsFolder)) OpenItem(item);
        else Notice(Lang.T("Sono troppi da aprire insieme", "Too many to open at once"));
    }

    /// <summary>Aspetta che Windows finisca, poi mostra com'è andata e sceglie i file arrivati.</summary>
    private async Task Do(Task<Outcome> work)
    {
        var outcome = await work;
        if (_closed) return;
        if (outcome.Error != null) Notice(outcome.Error);
        if (_search != null)
        {
            _ = Search(_filter.Text.Trim()); // l'elenco dei risultati non si aggiorna da solo
            return;
        }
        var here = outcome.Created.Where(p => FolderViews.Same(Path.GetDirectoryName(p) ?? "", _folder)).ToList();
        await Refresh(here.Count > 0 ? here : null);
    }

    private void CopySelection(bool cut)
    {
        var paths = _list.Selection.Select(i => i.Path).ToList();
        if (paths.Count == 0) return;
        if (!FileClipboard.Set(paths, cut))
        {
            Notice(Lang.T("Un altro programma sta usando gli appunti: riprova", "Another program is using the clipboard: try again"));
            return;
        }
        _list.SetCut(cut ? paths : []);
        CheckClipboard();
        Notice(cut ? Lang.T($"Da spostare: {paths.Count}", $"To move: {paths.Count}") : Lang.T($"Copiati: {paths.Count}", $"Copied: {paths.Count}"));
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
        _ = Do(cut ? _actions.Move(paths, _folder) : _actions.Copy(paths, _folder));
    }

    private void Receive(IReadOnlyList<string> paths, string folder, bool move) => _ = Do(move ? _actions.Move(paths, folder) : _actions.Copy(paths, folder));

    private void RenameSelection()
    {
        if (_list.Selection is [var only]) _list.BeginRename(only);
    }

    private void DeleteSelection(bool permanently)
    {
        var paths = _list.Selection.Select(i => i.Path).ToList();
        if (paths.Count == 0) return;
        _preview.Clear(); // un video aperto terrebbe occupato il file
        _ = Do(_actions.Delete(paths, permanently));
    }

    private async void Undo()
    {
        if (!_actions.CanUndo)
        {
            Notice(Lang.T("Niente da annullare", "Nothing to undo"));
            return;
        }
        await Do(_actions.Undo());
    }

    private async void Create(Task<Outcome> work)
    {
        await Do(work);
        if (work.Result.Created.Count == 1 && _list.Selection is [var created] && FolderViews.Same(created.Path, work.Result.Created[0])) _list.BeginRename(created);
    }

    // ---------- Menu ----------

    private void ShowMenu(bool fromKeyboard = false)
    {
        var chosen = _list.Selection;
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
            if (_search != null && only != null) Add("", Lang.T("Vai alla sua cartella", "Go to its folder"), () => Go(Path.GetDirectoryName(only.Path)!, Entrance.Deeper, only.Path));
            Line();
            Add("", Lang.T("Taglia", "Cut"), () => CopySelection(cut: true), "Ctrl+X");
            Add("", Lang.T("Copia", "Copy"), () => CopySelection(cut: false), "Ctrl+C");
            Add("", Lang.T("Copia percorso", "Copy path"), () => FileClipboard.SetText(string.Join(Environment.NewLine, chosen.Select(i => i.Path))), "Ctrl+Shift+C");
            Line();
            if (only != null) Add("", Lang.T("Rinomina", "Rename"), RenameSelection, "F2");
            Add("", Lang.T("Elimina", "Delete"), () => DeleteSelection(permanently: false), Lang.T("Canc", "Del"));
            Line();
            if (only != null) Add("", Lang.T("Proprietà", "Properties"), () => Launcher.ShowProperties(Handle, only.Path), Lang.T("Alt+Invio", "Alt+Enter"));
        }
        else
        {
            Add("", Lang.T("Nuova cartella", "New folder"), () => Create(_actions.NewFolder(_folder)), "Ctrl+Shift+N");
            Add("", Lang.T("Nuovo file di testo", "New text file"), () => Create(_actions.NewTextFile(_folder)));
            if (FileClipboard.HasFiles) Add("", Lang.T("Incolla", "Paste"), Paste, "Ctrl+V");
            Line();
            Add(CurrentView.Tiles ? "" : "", CurrentView.Tiles ? Lang.T("Mostra righe", "Show rows") : Lang.T("Mostra miniature", "Show thumbnails"), ToggleTiles);
            Add("", Lang.T("Usa questa vista dappertutto", "Use this view everywhere"), () =>
            {
                _views.UseEverywhere(CurrentView);
                Notice(Lang.T("Ora tutte le cartelle si vedono così", "All folders now look like this"));
            });
            Add(_hidden ? "" : "", _hidden ? Lang.T("Nascondi i file nascosti", "Hide hidden files") : Lang.T("Mostra i file nascosti", "Show hidden files"), ToggleHidden, "Ctrl+H");
            Line();
            Add("", Lang.T("Apri nel terminale", "Open in Terminal"), () => Launcher.OpenTerminal(_folder));
            Add("", Lang.T("Proprietà", "Properties"), () => Launcher.ShowProperties(Handle, _folder), Lang.T("Alt+Invio", "Alt+Enter"));
        }
        // I risultati di una ricerca stanno in cartelle diverse, e il menu di Windows ne vuole una sola
        var folders = chosen.Select(i => Path.GetDirectoryName(i.Path)!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (folders.Count <= 1)
            Add("", Lang.T("Altre opzioni di Windows", "More Windows options"), () =>
                ShowWindowsMenu(folders.FirstOrDefault() ?? _folder, chosen.Select(i => i.Path).ToList()));

        menu.Opened += (_, _) =>
        {
            if (VisualTreeHelper.GetChildrenCount(menu) == 0 || VisualTreeHelper.GetChild(menu, 0) is not UIElement body) return;
            var scale = new ScaleTransform();
            body.RenderTransform = scale;
            Motion.To(scale, ScaleTransform.ScaleXProperty, 1, 260, Motion.Pop, from: 0.9);
            Motion.To(scale, ScaleTransform.ScaleYProperty, 1, 260, Motion.Pop, from: 0.8);
            Motion.To(body, OpacityProperty, 1, 120, from: 0);
        };
        menu.PlacementTarget = _list;
        if (fromKeyboard)
        {
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Relative;
            (menu.HorizontalOffset, menu.VerticalOffset) = (90, 80);
        }
        menu.IsOpen = true;
    }

    private async void ShowWindowsMenu(string folder, List<string> paths)
    {
        SetStatus(Lang.T("Carico le opzioni di Windows…", "Loading the Windows options…"));
        bool rename = await ShellMenu.Show(Handle, folder, paths);
        if (_closed) return;
        ShowCount();
        if (rename) RenameSelection();
        await Refresh(); // dalle sue voci può essere successo di tutto
    }

    private IntPtr Handle => new WindowInteropHelper(this).Handle;

    private void ToggleHidden()
    {
        _hidden = !_hidden;
        _ = Refresh();
    }

    // ---------- Tastiera ----------

    /// <summary>Scrivendo nell'elenco si filtra subito.</summary>
    private void OnTyped(object sender, TextCompositionEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox || e.Text.Length == 0 || char.IsControl(e.Text[0]) || e.Text == " ") return;
        e.Handled = true;
        _filter.Focus();
        _filter.Text += e.Text;
        _filter.CaretIndex = _filter.Text.Length;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var with = Keyboard.Modifiers;
        bool writing = Keyboard.FocusedElement is TextBox { IsReadOnly: false };
        Action? action = (with, key) switch
        {
            (ModifierKeys.Alt, Key.Left) => GoBack,
            (ModifierKeys.Alt, Key.Right) => GoForward,
            (ModifierKeys.Alt, Key.Up) => GoUp,
            (ModifierKeys.Alt, Key.P) => TogglePreview,
            (ModifierKeys.Control, Key.L) => () => ShowAddress(true),
            (ModifierKeys.Control, Key.F) => () => _filter.Focus(),
            (ModifierKeys.Control, Key.H) => ToggleHidden,
            (ModifierKeys.Control, Key.N) => () => _openAnother(_folder),
            (ModifierKeys.Control | ModifierKeys.Shift, Key.N) => () => Create(_actions.NewFolder(_folder)),
            (ModifierKeys.None, Key.F5) => () => { _side.RefreshDrives(); _ = Refresh(); },
            _ when writing => null,
            (ModifierKeys.None, Key.Enter) => OpenSelection,
            (ModifierKeys.Alt, Key.Enter) => () => Launcher.ShowProperties(Handle, _list.Selection is [var only] ? only.Path : _folder),
            (ModifierKeys.None, Key.Back) => GoBack,
            (ModifierKeys.None, Key.F2) => RenameSelection,
            (ModifierKeys.None, Key.Delete) => () => DeleteSelection(permanently: false),
            (ModifierKeys.Shift, Key.Delete) => () => DeleteSelection(permanently: true),
            (ModifierKeys.Control, Key.C) when Keyboard.FocusedElement is not TextBox => () => CopySelection(cut: false),
            (ModifierKeys.Control, Key.X) => () => CopySelection(cut: true),
            (ModifierKeys.Control | ModifierKeys.Shift, Key.C) => () => FileClipboard.SetText(string.Join(Environment.NewLine, _list.Selection.Select(i => i.Path))),
            (ModifierKeys.Control, Key.V) => Paste,
            (ModifierKeys.Control, Key.Z) => Undo,
            (ModifierKeys.Control, Key.A) when Keyboard.FocusedElement is not TextBox => _list.SelectAll,
            (ModifierKeys.None, Key.Apps) or (ModifierKeys.Shift, Key.F10) => () => ShowMenu(fromKeyboard: true),
            (ModifierKeys.None, Key.Escape) => () =>
            {
                if (_filter.Text.Length > 0) _filter.Text = "";
                else _list.ClearSelection();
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
            e.Handled = _list.OnKey(key, extend: with == ModifierKeys.Shift, e.IsRepeat);
    }
}
