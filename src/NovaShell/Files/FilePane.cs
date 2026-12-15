using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using ManagedShell.AppBar;
using NovaShell.Controls;
using NovaShell.Services;

namespace NovaShell.Files;

/// <summary>
/// Una cartella aperta: percorso, cronologia, filtro, elenco e i cassetti che ne escono. Una finestra ne ha una o due.
/// Non tocca i file: quello che si vuole farne lo dice alla finestra.
/// </summary>
public sealed partial class FilePane : DockPanel
{
    public const double PreviewWidth = 290;
    private const double ActionsHeight = 54;

    private readonly FolderViews _views;
    private readonly FileList _list = new();
    private readonly PreviewPane _preview = new();
    private readonly DrawerPanel _previewDrawer, _actionsDrawer, _lockDrawer;
    private readonly LockCard _lock = new();
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
    private readonly StackPanel _path = new() { Orientation = Orientation.Horizontal };
    private readonly TextBox _address, _filter;
    private readonly TextBlock _filterHint = Ui.Text("", 12.5, "SubtleTextBrush");
    private readonly TextBlock _status = Ui.Text("", 11.5, "SubtleTextBrush");
    private readonly TextBlock _viewIcon = Ui.Icon("", 14, "TextBrush");
    private readonly Button _backButton, _forwardButton, _upButton;
    private readonly DockPanel _top;
    private readonly Border _mark = new() { CornerRadius = new CornerRadius(18), BorderThickness = new Thickness(1.5), IsHitTestVisible = false, Opacity = 0 };
    private bool _previewOpen, _actionsOpen, _lockOpen;

    private sealed record Visit(string Folder, string? Chosen = null, double Scroll = 0);

    private readonly Stack<Visit> _back = new(), _forward = new();
    private string _folder = "";
    private bool _hidden;
    private List<FileItem> _all = new(); // com'è sul disco, senza filtro né ordine
    private CancellationTokenSource _load = new();
    private CancellationTokenSource? _search;
    private FolderWatcher? _watcher;
    private DispatcherTimer? _notice;
    private bool _refreshing, _refreshAgain, _closed;

    public FilePane(FolderViews views, bool hidden)
    {
        (_views, _hidden) = (views, hidden);
        Margin = new Thickness(12, 0, 10, 0);

        _backButton = FilesWindow.Tool("", Lang.T("Indietro", "Back"), GoBack);
        _forwardButton = FilesWindow.Tool("", Lang.T("Avanti", "Forward"), GoForward);
        _upButton = FilesWindow.Tool("", Lang.T("Cartella superiore", "Up"), GoUp);
        _address = FilesWindow.Box();
        _address.Visibility = Visibility.Collapsed;
        _address.KeyDown += OnAddressKey;
        _address.LostKeyboardFocus += (_, _) => ShowAddress(false);
        _filter = FilesWindow.Box();
        _filter.Padding = new Thickness(32, 0, 10, 0);
        _filter.TextChanged += (_, _) => OnFilter();
        _filter.PreviewKeyDown += OnFilterKey;
        _filterHint.Text = Lang.T("Filtra", "Filter");
        _filterHint.Margin = new Thickness(35, 0, 0, 0);
        _filterHint.IsHitTestVisible = false;
        var glass = Ui.Icon("", 12, "SubtleTextBrush");
        glass.HorizontalAlignment = HorizontalAlignment.Left;
        glass.Margin = new Thickness(12, 0, 0, 0);
        glass.IsHitTestVisible = false;
        var filter = new Grid { Width = 170, Children = { _filter, _filterHint, glass }, ClipToBounds = true, Margin = new Thickness(8, 0, 6, 0) };
        WindowChrome.SetIsHitTestVisibleInChrome(filter, true);
        var view = FilesWindow.Tool("", Lang.T("Righe o miniature", "Rows or thumbnails"), ToggleTiles);
        view.Content = _viewIcon;
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Children = { filter, view } };
        SetDock(tools, Dock.Right);
        var moves = new StackPanel { Orientation = Orientation.Horizontal, Children = { _backButton, _forwardButton, _upButton }, Margin = new Thickness(0, 0, 8, 0) };
        SetDock(moves, Dock.Left);
        var place = new Grid { Children = { _path, _address }, ClipToBounds = true };
        place.SizeChanged += (_, e) => { if (e.WidthChanged) BuildPath(animate: false); };
        _top = new DockPanel { Height = 52, Children = { tools, moves, place } };

        // In poco spazio restano l'elenco e il percorso: il filtro è solo un'icona finché non serve
        double filterWidth = 0;
        void FitFilter(double milliseconds)
        {
            bool narrow = _top.ActualWidth < 500, used = _filter.IsKeyboardFocused || _filter.Text.Length > 0;
            double width = narrow ? used ? 150 : 34 : used ? 230 : 170;
            if (width == filterWidth) return;
            filterWidth = width;
            if (milliseconds > 0) Motion.To(filter, WidthProperty, width, milliseconds, Motion.Glide, from: filter.ActualWidth);
            else Motion.Set(filter, WidthProperty, width);
        }
        _filter.IsKeyboardFocusedChanged += (_, _) => FitFilter(260);
        _top.SizeChanged += (_, _) => FitFilter(0);

        _previewDrawer = new DrawerPanel(AppBarEdge.Right, _preview)
        {
            Width = PreviewWidth + DrawerPanel.Slack, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 18), IsHitTestVisible = false,
        };
        _actionsDrawer = new DrawerPanel(AppBarEdge.Bottom, _buttons)
        {
            Height = ActionsHeight + DrawerPanel.Slack, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false,
        };
        _lockDrawer = new DrawerPanel(AppBarEdge.Top, _lock)
        {
            Height = LockCard.Room + DrawerPanel.Slack, MaxWidth = 560, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false,
        };
        _lock.Closed += () => DismissLock();
        var inside = new Grid { ClipToBounds = true, Children = { _list, _actionsDrawer, _previewDrawer, _lockDrawer } };
        var card = new Border { CornerRadius = new CornerRadius(18), Child = inside };
        card.SetResourceReference(Border.BackgroundProperty, "ContainerBrush");
        _mark.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        _status.Margin = new Thickness(14, 0, 0, 0);
        _status.Height = 16;
        var foot = new Border { Height = 26, Child = _status };
        SetDock(_top, Dock.Top);
        SetDock(foot, Dock.Bottom);
        Children.Add(_top);
        Children.Add(foot);
        Children.Add(new Grid { Children = { card, _mark } });

        _list.SelectionChanged += OnSelectionChanged;
        _list.SortRequested += by => SetView(CurrentView with { Sort = by, Descending = CurrentView.Sort == by ? !CurrentView.Descending : by is SortBy.Date or SortBy.Size });
    }

    /// <summary>Si è arrivati in un'altra cartella.</summary>
    public event Action? Moved;
    public event Action? SelectionChanged;
    /// <summary>File lasciati sul percorso: quali, dove, se spostarli.</summary>
    public event Action<IReadOnlyList<string>, string, bool>? Dropped;

    public FileList List => _list;
    public string Folder => _folder;
    public bool IsSearching => _search != null;
    public bool HasFilter => _filter.Text.Length > 0;

    /// <summary>Spazio lasciato in alto a destra ai pulsanti della finestra.</summary>
    public double ToolsRoom { set => _top.Margin = new Thickness(0, 0, value, 0); }

    /// <summary>Con due riquadri, quello su cui agiscono i tasti.</summary>
    public bool IsMarked { set => Motion.To(_mark, OpacityProperty, value ? 1 : 0, 160); }

    public bool ShowsHidden
    {
        get => _hidden;
        set
        {
            _hidden = value;
            _ = Refresh();
        }
    }

    public void Close()
    {
        _closed = true;
        _load.Cancel();
        _search?.Cancel();
        _weighing?.Cancel();
        _weighingAll?.Cancel();
        _watcher?.Dispose();
        _notice?.Stop();
        _preview.Stop();
    }

    // ---------- Muoversi ----------

    /// <param name="select">File da scegliere all'arrivo.</param>
    public void Go(string folder, Entrance entrance = Entrance.Elsewhere, string? select = null)
    {
        if (_folder.Length > 0 && FolderViews.Same(folder, _folder))
        {
            _filter.Text = "";
            if (select != null) _list.Select([select]);
            return;
        }
        if (_folder.Length > 0) _back.Push(Here());
        _forward.Clear();
        _ = Open(new Visit(folder, select), entrance);
    }

    private Visit Here() => new(_folder, _list.Selection.FirstOrDefault()?.Path, _list.Scrolled);

    public void GoBack()
    {
        if (!_back.TryPop(out var visit)) return;
        _forward.Push(Here());
        _ = Open(visit, Entrance.Back);
    }

    public void GoForward()
    {
        if (!_forward.TryPop(out var visit)) return;
        _back.Push(Here());
        _ = Open(visit, Entrance.Deeper);
    }

    public void GoUp()
    {
        if (Path.GetDirectoryName(_folder) is not { Length: > 0 } parent) return;
        Go(parent, Entrance.Back, select: _folder);
    }

    public FolderView CurrentView => _views[_folder];

    private async Task Open(Visit visit, Entrance entrance)
    {
        _load.Cancel();
        _search?.Cancel();
        _search = null;
        _watcher?.Dispose();
        _watcher = null;
        var cancel = (_load = new CancellationTokenSource()).Token;
        _folder = _list.Folder = visit.Folder;
        _all = new();
        if (_filter.Text.Length > 0) _filter.Text = "";
        BuildPath(animate: true);
        DismissLock();
        _weighingAll?.Cancel();
        _unweighable.Clear();
        (_backButton.IsEnabled, _backButton.Opacity) = _back.Count > 0 ? (true, 1) : (false, 0.35);
        (_forwardButton.IsEnabled, _forwardButton.Opacity) = _forward.Count > 0 ? (true, 1) : (false, 0.35);
        bool hasParent = Path.GetDirectoryName(_folder) is { Length: > 0 };
        (_upButton.IsEnabled, _upButton.Opacity) = hasParent ? (true, 1) : (false, 0.35);
        ShowViewIcon();
        SetStatus("");
        Moved?.Invoke();
        _list.Leave(entrance);

        var found = new List<FileItem>();
        var reading = FolderReader.Read(_folder, _hidden, block => { lock (found) found.AddRange(block); }, cancel);
        bool shown = false;
        void Present(List<FileItem> items)
        {
            if (shown) _list.Update(items, CurrentView);
            else _list.Show(items, CurrentView, entrance, visit.Scroll);
            shown = true;
        }
        try
        {
            // Quasi sempre finisce prima della pausa: altrimenti si mostra quello che c'è e si continua
            for (int wait = 300; await Task.WhenAny(reading, Task.Delay(wait, CancellationToken.None)) != reading; wait = 500)
            {
                if (cancel.IsCancellationRequested) return;
                lock (found) _all = found.ToList();
                if (_all.Count == 0) _list.ShowMessage(Lang.T("Sto leggendo…", "Reading…"));
                else
                {
                    var partial = await Arranged(_all);
                    if (cancel.IsCancellationRequested) return;
                    _list.ShowMessage(null);
                    Present(partial);
                    SetStatus(Lang.T($"{_all.Count:N0} finora…", $"{_all.Count:N0} so far…"));
                }
            }
            await reading;
            lock (found) _all = found.ToList();
            var all = await Arranged(_all);
            if (cancel.IsCancellationRequested) return;
            _list.ShowMessage(all.Count == 0 ? EmptyText : null);
            Present(all);
            if (visit.Chosen != null) _list.Select([visit.Chosen]);
            Watch();
            ShowCount();
            WeighAll();
        }
        catch (OperationCanceledException)
        {
        }
        catch (DirectoryNotFoundException)
        {
            await GoToNearest(cancel);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (cancel.IsCancellationRequested) return;
            string folder = _folder;
            _list.ShowMessage(ex is UnauthorizedAccessException ? Lang.T("Non hai il permesso di vedere questa cartella", "You don't have permission to see this folder") : ex.Message,
                Lang.T("Apri in Esplora file", "Open in File Explorer"), () => WindowsExplorer.Open(folder));
        }
    }

    /// <summary>La cartella non c'è più: si sale alla prima che esiste.</summary>
    private async Task GoToNearest(CancellationToken cancel)
    {
        string gone = _folder;
        string? nearest = await Task.Run(() =>
        {
            string? folder = gone;
            while (folder != null && !Directory.Exists(folder)) folder = Path.GetDirectoryName(folder);
            return folder;
        });
        if (cancel.IsCancellationRequested || _closed) return;
        await Open(new Visit(nearest ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), Entrance.Back);
        Notice(Lang.T($"«{SidePane.NameOf(gone)}» non c'è più", $"“{SidePane.NameOf(gone)}” no longer exists"));
    }

    private static string EmptyText => Lang.T("Cartella vuota", "Empty folder");

    private void Watch()
    {
        _watcher?.Dispose();
        _watcher = new FolderWatcher(_folder, () => Dispatcher.BeginInvoke(() => _ = Refresh()), _all.Count > 3000 ? 2000 : 250);
    }

    /// <summary>Filtro e ordine. Sulle cartelle grandi lavora fuori dalla finestra.</summary>
    private Task<List<FileItem>> Arranged(List<FileItem> items)
    {
        string filter = _search == null ? _filter.Text.Trim() : "";
        var view = CurrentView;
        List<FileItem> Arrange()
        {
            var list = items.Where(i => filter.Length == 0 || i.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase)).Select(i => i.Weighed()).ToList();
            list.Sort(FileItem.Order(view.Sort, view.Descending));
            return list;
        }
        return items.Count < 3000 ? Task.FromResult(Arrange()) : Task.Run(Arrange);
    }

    private async Task Rearrange()
    {
        var load = _load;
        string text = _filter.Text;
        var items = await Arranged(_all);
        if (load != _load || text != _filter.Text) return; // intanto è cambiato tutto
        _list.Update(items, CurrentView);
        _list.ShowMessage(items.Count > 0 ? null : text.Trim().Length > 0 ? Lang.T("Niente con questo nome. Invio cerca anche nelle sottocartelle", "Nothing with this name. Enter also searches subfolders") : EmptyText);
        ShowCount();
        WeighAll();
    }

    /// <summary>Rilegge la cartella senza che si noti: cambia solo ciò che è cambiato.</summary>
    public async Task Refresh(IReadOnlyList<string>? select = null)
    {
        if (_closed || _search != null) return;
        if (_refreshing)
        {
            _refreshAgain = true;
            return;
        }
        if (_list.IsRenaming && select == null)
        {
            Later.Run(500, () => _ = Refresh()); // la casella del nome non deve sparire
            return;
        }
        _refreshing = true;
        var load = _load;
        try
        {
            var found = new List<FileItem>();
            await FolderReader.Read(_folder, _hidden, block => { lock (found) found.AddRange(block); }, load.Token);
            if (load != _load || _search != null) return;
            foreach (string changed in ChangedFolders(_all, found)) FolderSizes.Forget(changed);
            _all = found;
            await Rearrange();
            if (select != null && load == _load) _list.Select(select);
        }
        catch (OperationCanceledException)
        {
        }
        catch (DirectoryNotFoundException)
        {
            if (load == _load) await GoToNearest(load.Token);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Rete caduta per un momento: si tiene quello che si vedeva
        }
        finally
        {
            _refreshing = false;
        }
        if (_refreshAgain)
        {
            _refreshAgain = false;
            await Refresh();
        }
    }

    // ---------- Percorso ----------

    /// <summary>Da una cartella conosciuta in giù, o dal disco. Se non ci sta tutto si accorcia in mezzo.</summary>
    private void BuildPath(bool animate)
    {
        if (_folder.Length == 0) return;
        var steps = new List<string>();
        for (string? folder = _folder; folder is { Length: > 0 }; folder = Path.GetDirectoryName(folder))
        {
            steps.Insert(0, folder);
            if (_views.Favourites.Any(f => FolderViews.Same(f, folder))) break;
        }
        double room = ((FrameworkElement)_path.Parent).ActualWidth;
        var old = _path.Children.OfType<Button>().Select(b => (string)b.Tag).ToList();
        _path.Children.Clear();
        double used = 0;
        var pills = new List<Button>();
        for (int i = steps.Count - 1; i >= 0; i--)
        {
            string step = steps[i];
            var text = Ui.Text(SidePane.NameOf(step), 12.5, i == steps.Count - 1 ? "AccentBrush" : "TextBrush", bold: i == steps.Count - 1);
            text.MaxWidth = room > 0 ? Math.Clamp(room - 80, 30, 190) : 190; // quella aperta deve starci sempre
            text.TextTrimming = TextTrimming.CharacterEllipsis;
            var pill = Pill(text, step);
            pill.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            bool more = i > 0;
            if (pills.Count > 0 && room > 0 && used + pill.DesiredSize.Width + (more ? 44 : 0) > room)
            {
                pills.Insert(0, Pill(Ui.Text("…", 12.5, "TextBrush"), step));
                break;
            }
            used += pill.DesiredSize.Width;
            pills.Insert(0, pill);
        }
        foreach (var pill in pills)
        {
            _path.Children.Add(pill);
            if (!animate || old.Contains((string)pill.Tag)) continue;
            var move = new TranslateTransform();
            pill.RenderTransform = move;
            Motion.To(move, TranslateTransform.XProperty, 0, 360, Motion.Pop, from: -16);
            Motion.To(pill, OpacityProperty, 1, 200, from: 0);
        }
    }

    private Button Pill(TextBlock text, string folder)
    {
        var pill = Ui.Button(text, () =>
        {
            if (FolderViews.Same(folder, _folder)) ShowAddress(true);
            else Go(folder, Entrance.Back, select: ChildTowards(folder));
        });
        pill.Height = 32;
        pill.Padding = new Thickness(13, 0, 13, 0);
        pill.Margin = new Thickness(0, 0, 4, 0);
        pill.Focusable = false;
        pill.Tag = folder;
        pill.SetResourceReference(BackgroundProperty, "ContainerBrush");
        pill.ToolTip = folder;
        WindowChrome.SetIsHitTestVisibleInChrome(pill, true);
        pill.AllowDrop = true;
        pill.DragOver += (_, e) =>
        {
            e.Effects = FileList.EffectFor(e, folder);
            e.Handled = true;
        };
        pill.Drop += (_, e) =>
        {
            var effect = FileList.EffectFor(e, folder);
            e.Handled = true;
            e.Effects = effect == DragDropEffects.None ? effect : DragDropEffects.Copy;
            if (effect != DragDropEffects.None) Dropped?.Invoke((string[])e.Data.GetData(DataFormats.FileDrop), folder, effect == DragDropEffects.Move);
        };
        return pill;
    }

    /// <summary>Risalendo, la cartella da cui si viene resta scelta.</summary>
    private string? ChildTowards(string ancestor)
    {
        string? child = _folder;
        while (child != null && Path.GetDirectoryName(child) is { } parent && !FolderViews.Same(parent, ancestor)) child = parent;
        return child;
    }

    public void ShowAddress(bool show)
    {
        if (show == _address.IsVisible) return;
        _address.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        _path.Visibility = show ? Visibility.Hidden : Visibility.Visible;
        if (!show) return;
        _address.Text = _folder;
        _address.Focus();
        _address.SelectAll();
    }

    private async void OnAddressKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        e.Handled = true;
        string text = Environment.ExpandEnvironmentVariables(_address.Text.Trim().Trim('"'));
        _list.TakeFocus();
        ShowAddress(false);
        if (e.Key == Key.Escape || text.Length == 0) return;
        if (text.Length == 2 && text[1] == ':') text += "\\";
        // Un computer spento in rete può far aspettare a lungo: intanto si continua a usare la finestra
        SetStatus(Lang.T("Cerco la cartella…", "Looking for the folder…"));
        var load = _load;
        var (folder, file) = await Task.Run(() => Directory.Exists(text) && Path.IsPathRooted(text) ? (Path.GetFullPath(text), null)
            : File.Exists(text) && Path.IsPathRooted(text) ? (Path.GetDirectoryName(Path.GetFullPath(text)), Path.GetFullPath(text)) : (null, (string?)null));
        if (_closed || load != _load) return; // nel frattempo si è andati altrove
        ShowCount();
        if (folder != null) Go(folder, Entrance.Elsewhere, file);
        else Notice(Lang.T("Questa cartella non c'è", "This folder doesn't exist"));
    }

    // ---------- Filtro e ricerca ----------

    private void OnFilter()
    {
        _filterHint.Visibility = _filter.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        bool searched = _search != null;
        _search?.Cancel();
        _search = null;
        if (_all.Count == 0 && !searched) return;
        _list.ScrollToTop();
        _ = Rearrange();
    }

    private void OnFilterKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter when _filter.Text.Trim().Length > 0: _ = Search(_filter.Text.Trim()); break;
            case Key.Escape:
                _filter.Text = "";
                _list.TakeFocus();
                break;
            case Key.Down:
                _list.TakeFocus();
                if (_list.Selection.Count == 0) _list.OnKey(Key.Down, false, false);
                break;
            default: return;
        }
        e.Handled = true;
    }

    public void FocusFilter() => _filter.Focus();

    public void Type(string text)
    {
        _filter.Focus();
        _filter.Text += text;
        _filter.CaretIndex = _filter.Text.Length;
    }

    public void ClearFilter() => _filter.Text = "";

    /// <summary>L'elenco dei risultati non si aggiorna da solo.</summary>
    public void SearchAgain() => _ = Search(_filter.Text.Trim());

    private async Task Search(string text)
    {
        _search?.Cancel();
        var search = _search = new CancellationTokenSource();
        var found = new List<FileItem>();
        var searching = FolderReader.Search(_folder, text, _hidden, block => { lock (found) found.AddRange(block); }, search.Token);
        int shown = -1;
        async Task Present()
        {
            List<FileItem> now;
            lock (found) now = found.ToList();
            if (now.Count == shown) return;
            shown = now.Count;
            now = await Arranged(now);
            if (search == _search) _list.Update(now, CurrentView with { Tiles = false });
        }
        _list.ShowMessage(null);
        try
        {
            while (await Task.WhenAny(searching, Task.Delay(250)) != searching)
            {
                if (search != _search) return;
                await Present();
                SetStatus(Lang.T($"Cerco in «{SidePane.NameOf(_folder)}»… {Math.Max(0, shown):N0} trovati", $"Searching “{SidePane.NameOf(_folder)}”… {Math.Max(0, shown):N0} found"));
            }
            int skipped = await searching;
            await Present();
            if (search != _search) return;
            if (shown == 0) _list.ShowMessage(Lang.T("Nessun risultato, nemmeno nelle sottocartelle", "No results, not even in subfolders"));
            SetStatus(Lang.T($"{shown:N0} trovati", $"{shown:N0} found") + (skipped == 0 ? "" : Lang.T($", {skipped} cartelle senza permesso", $", {skipped} folders without permission")));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (search == _search) Notice(ex.Message);
        }
    }

    // ---------- Vista ----------

    private void SetView(FolderView view)
    {
        _views.Set(_folder, view);
        ShowViewIcon();
        _ = Rearrange();
    }

    public void ToggleTiles() => SetView(CurrentView with { Tiles = !CurrentView.Tiles });

    private void ShowViewIcon() => _viewIcon.Text = CurrentView.Tiles ? "" : "";

    public void SetStatus(string text)
    {
        if (_notice is { IsEnabled: true }) return; // prima si finisce di leggere l'avviso
        _status.Text = text;
    }

    public void ShowCount()
    {
        if (_search != null) return;
        var chosen = _list.Selection;
        string text = _list.Count == 1 ? Lang.T("1 elemento", "1 item") : Lang.T($"{_list.Count:N0} elementi", $"{_list.Count:N0} items");
        if (chosen.Count > 0)
        {
            long size = _weight?.Bytes ?? chosen.Sum(i => i.Size);
            text += Lang.T(chosen.Count == 1 ? ", 1 scelto" : $", {chosen.Count:N0} scelti", $", {chosen.Count:N0} selected") + (size > 0 ? $" ({FileIcons.SizeText(size)}{(_counting ? "…" : "")})" : "");
        }
        SetStatus(text);
    }

    /// <summary>Qualcosa da sapere: resta qualche secondo al posto del conteggio.</summary>
    public void Notice(string text)
    {
        if (_closed) return;
        _status.Text = text;
        _status.SetResourceReference(TextBlock.ForegroundProperty, "AlertBrush");
        Motion.To(_status, OpacityProperty, 1, 200, from: 0);
        if (_notice == null)
        {
            _notice = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
            _notice.Tick += (_, _) =>
            {
                _notice.Stop();
                _status.SetResourceReference(TextBlock.ForegroundProperty, "SubtleTextBrush");
                ShowCount();
            };
        }
        _notice.Stop();
        _notice.Start();
    }

    // ---------- Cassetti ----------

    private void OnSelectionChanged()
    {
        WeighSelection();
        SelectionChanged?.Invoke();
        ShowCount();
    }

    /// <summary>Un video aperto terrebbe occupato il file.</summary>
    public void ReleaseFiles() => _preview.Stop();

    /// <param name="items">Cosa mostrare nell'anteprima, anche scelto nell'altro riquadro; null per chiuderla.</param>
    public void ShowPreview(IReadOnlyList<FileItem>? items)
    {
        if (items != null) _preview.Show(items);
        else _preview.Stop();
        bool open = items != null;
        if (open == _previewOpen) return;
        _previewOpen = open;
        Slide(_previewDrawer, open, () => { if (!_previewOpen) _preview.Clear(); });
        _list.ResizeTo(open ? PreviewWidth : 0);
        _actionsDrawer.Margin = _lockDrawer.Margin = new Thickness(0, 0, open ? PreviewWidth : 0, 0);
    }

    public void ShowWeight(FolderSize size, bool counting) => _preview.ShowWeight(size, counting);

    /// <summary>I comandi dal bordo basso; nessuno per farli rientrare.</summary>
    public void ShowButtons(IReadOnlyList<Button> buttons)
    {
        bool open = buttons.Count > 0;
        if (open)
        {
            _buttons.Children.Clear();
            foreach (var button in buttons)
            {
                (button.Width, button.Height) = (42, 40);
                button.Margin = new Thickness(3, 0, 3, 0);
                _buttons.Children.Add(button);
            }
            _actionsDrawer.Width = buttons.Count * 48 + 24 + 2 * DrawerPanel.Radius;
        }
        if (open == _actionsOpen) return;
        _actionsOpen = open;
        Slide(_actionsDrawer, open);
    }

    /// <param name="retry">Riprova tutto; null se si voleva solo sapere chi lo usa.</param>
    /// <param name="skip">Va avanti senza i file occupati; null se lo sono tutti.</param>
    public void ShowLock(string file, IReadOnlyList<FileUser> users, Action? retry, Action? skip)
    {
        _lock.Show(file, users, retry, skip);
        if (_lockOpen) return;
        _lockOpen = true;
        Slide(_lockDrawer, true);
    }

    /// <summary>Vero se c'era qualcosa da chiudere.</summary>
    public bool DismissLock()
    {
        if (!_lockOpen) return false;
        _lockOpen = false;
        Slide(_lockDrawer, false);
        return true;
    }

    private static void Slide(DrawerPanel drawer, bool open, Action? done = null)
    {
        drawer.IsHitTestVisible = open;
        Motion.To(drawer, DrawerPanel.ProgressProperty, open ? 1 : 0, open ? 420 : 220, open ? Motion.Pop : Motion.Leave, done: done);
    }
}
