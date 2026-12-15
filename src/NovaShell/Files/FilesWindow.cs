using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using ManagedShell.AppBar;
using NovaShell.Controls;
using NovaShell.Services;

namespace NovaShell.Files;

/// <summary>Una finestra dell'esplora file: dove si è, cosa si vede e cosa succede ai file.</summary>
public sealed partial class FilesWindow : Window
{
    private const double PreviewWidth = 290, ActionsHeight = 54;

    private readonly FolderViews _views;
    private readonly Action<string> _openAnother;
    private readonly FileActions _actions;
    private readonly SidePane _side;
    private readonly FileList _list = new();
    private readonly PreviewPane _preview = new();
    private readonly DrawerPanel _previewDrawer, _actionsDrawer;
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
    private readonly StackPanel _path = new() { Orientation = Orientation.Horizontal };
    private readonly TextBox _address, _filter;
    private readonly TextBlock _filterHint = Ui.Text("", 12.5, "SubtleTextBrush");
    private readonly TextBlock _status = Ui.Text("", 11.5, "SubtleTextBrush");
    private readonly TextBlock _viewIcon = Ui.Icon("", 14, "TextBrush");
    private readonly Button _backButton, _forwardButton, _upButton;
    private readonly Border _frame;
    private bool _previewOpen, _actionsOpen, _hasClip;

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

    /// <param name="openAnother">Apre una cartella in un'altra finestra.</param>
    public FilesWindow(FolderViews views, Action<string> openAnother)
    {
        (_views, _openAnother) = (views, openAnother);
        _hidden = ShowsHidden();
        Title = Lang.T("File", "Files");
        (Width, Height) = views.Size;
        (MinWidth, MinHeight) = (420, 320);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        UseLayoutRounding = true;
        FontFamily = (FontFamily)FindResource("UiFont");
        SetResourceReference(ForegroundProperty, "TextBrush");
        SetResourceReference(BackgroundProperty, "SurfaceBrush");
        // Barra del titolo nostra, ma per Windows resta una finestra normale: così il tiling la riconosce
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 52, CornerRadius = default, GlassFrameThickness = new Thickness(0, 0, 0, 1), ResizeBorderThickness = new Thickness(6), UseAeroCaptionButtons = false });
        var handle = new WindowInteropHelper(this).EnsureHandle();
        _actions = new FileActions(handle);
        HwndSource.FromHwnd(handle)!.AddHook(OnMessage);

        _side = new SidePane(views) { Width = 178, Margin = new Thickness(10, 12, 0, 12) };
        _side.Chosen += path => Go(path, Entrance.Elsewhere);
        _side.ChosenAside += openAnother;
        _side.Dropped += Receive;

        _backButton = Tool("", Lang.T("Indietro", "Back"), GoBack);
        _forwardButton = Tool("", Lang.T("Avanti", "Forward"), GoForward);
        _upButton = Tool("", Lang.T("Cartella superiore", "Up"), GoUp);
        _address = Box();
        _address.Visibility = Visibility.Collapsed;
        _address.KeyDown += OnAddressKey;
        _address.LostKeyboardFocus += (_, _) => ShowAddress(false);
        _filter = Box();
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
        // In poco spazio restano l'elenco e il percorso: il filtro è solo un'icona finché non serve
        double filterWidth = 0;
        void FitFilter(double milliseconds)
        {
            bool narrow = ActualWidth < 780, used = _filter.IsKeyboardFocused || _filter.Text.Length > 0;
            double width = narrow ? used ? 150 : 34 : used ? 230 : 170;
            if (width == filterWidth) return;
            filterWidth = width;
            if (milliseconds > 0) Motion.To(filter, WidthProperty, width, milliseconds, Motion.Glide, from: filter.ActualWidth);
            else Motion.Set(filter, WidthProperty, width);
        }
        _filter.IsKeyboardFocusedChanged += (_, _) => FitFilter(260);
        SizeChanged += (_, _) =>
        {
            FitFilter(0);
            _side.Visibility = ActualWidth < 700 ? Visibility.Collapsed : Visibility.Visible;
        };

        var view = Tool("", Lang.T("Righe o miniature", "Rows or thumbnails"), ToggleTiles);
        view.Content = _viewIcon;
        var tools = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                filter, view, Tool("", Lang.T("Anteprima (Alt+P)", "Preview (Alt+P)"), TogglePreview),
                new Border { Width = 10 },
                Tool("", Lang.T("Riduci a icona", "Minimise"), () => WindowState = WindowState.Minimized, 10),
                Tool("", Lang.T("Ingrandisci", "Maximise"), () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized, 10),
                Tool("", Lang.T("Chiudi", "Close"), Close, 10),
            },
        };
        DockPanel.SetDock(tools, Dock.Right);
        var moves = new StackPanel { Orientation = Orientation.Horizontal, Children = { _backButton, _forwardButton, _upButton }, Margin = new Thickness(0, 0, 8, 0) };
        DockPanel.SetDock(moves, Dock.Left);
        var place = new Grid { Children = { _path, _address }, ClipToBounds = true };
        place.SizeChanged += (_, e) => { if (e.WidthChanged) BuildPath(animate: false); };
        var top = new DockPanel { Height = 52, Children = { tools, moves, place } };

        _list.Margin = new Thickness(0, 0, 0, 0);
        _previewDrawer = new DrawerPanel(AppBarEdge.Right, _preview)
        {
            Width = PreviewWidth + DrawerPanel.Slack, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 18), IsHitTestVisible = false,
        };
        _actionsDrawer = new DrawerPanel(AppBarEdge.Bottom, _buttons)
        {
            Height = ActionsHeight + DrawerPanel.Slack, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false,
        };
        var inside = new Grid { ClipToBounds = true, Children = { _list, _actionsDrawer, _previewDrawer } };
        var card = new Border { CornerRadius = new CornerRadius(18), Child = inside };
        card.SetResourceReference(Border.BackgroundProperty, "ContainerBrush");
        _status.Margin = new Thickness(14, 0, 0, 0);
        _status.Height = 16;
        var foot = new Border { Height = 26, Child = _status };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(foot, Dock.Bottom);
        var main = new DockPanel { Margin = new Thickness(12, 0, 10, 0), Children = { top, foot, card } };
        DockPanel.SetDock(_side, Dock.Left);
        _frame = new Border { Child = new DockPanel { Children = { _side, main } } };
        Content = _frame;

        _list.SelectionChanged += OnSelectionChanged;
        _list.SortRequested += by => SetView(CurrentView with { Sort = by, Descending = CurrentView.Sort == by ? !CurrentView.Descending : by is SortBy.Date or SortBy.Size });
        _list.Opened += OpenItem;
        _list.OpenedAside += item => _openAnother(item.Path);
        _list.MenuRequested += () => ShowMenu();
        _list.Renamed += (item, name) => _ = Do(_actions.Rename(item.Path, name));
        _list.Dropped += Receive;

        PreviewKeyDown += OnKeyDown;
        PreviewTextInput += OnTyped;
        MouseDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.XButton1) GoBack();
            if (e.ChangedButton == MouseButton.XButton2) GoForward();
        };
        StateChanged += (_, _) => FitMaximized();
        Activated += (_, _) => CheckClipboard();
        Closed += (_, _) => OnClosed();
        Icon = WindowIcon();
        Theme.Changed += OnTheme;
    }

    public string Folder => _folder;

    private static Button Tool(string glyph, string hint, Action click, double size = 13)
    {
        var button = Ui.Button(Ui.Icon(glyph, size, "TextBrush"), click);
        (button.Width, button.Height) = (34, 34);
        button.Padding = new Thickness(0);
        button.Focusable = false;
        button.ToolTip = hint;
        button.VerticalAlignment = VerticalAlignment.Center;
        WindowChrome.SetIsHitTestVisibleInChrome(button, true);
        return button;
    }

    /// <summary>Casella arrotondata, per il percorso e per il filtro.</summary>
    internal static TextBox Box(string background = "ContainerBrush")
    {
        var text = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
        text.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(16));
        border.SetResourceReference(Border.BackgroundProperty, background);
        border.AppendChild(text);
        var box = new TextBox
        {
            Height = 32, FontSize = 12.5, Padding = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Left, HorizontalContentAlignment = HorizontalAlignment.Left, BorderThickness = default,
            Template = new ControlTemplate(typeof(TextBox)) { VisualTree = border },
        };
        box.SetResourceReference(ForegroundProperty, "TextBrush");
        box.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, "AccentBrush");
        box.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.SelectionBrushProperty, "AccentBrush");
        WindowChrome.SetIsHitTestVisibleInChrome(box, true);
        return box;
    }

    private void OnTheme() => Icon = WindowIcon();

    /// <summary>Una cartella con i colori del tema: nella barra si distingue da NovaShell.</summary>
    private BitmapSource WindowIcon()
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRoundedRectangle((Brush)FindResource("AccentBrush"), null, new Rect(0, 0, 48, 48), 14, 14);
            var glyph = new FormattedText("", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface((FontFamily)FindResource("IconFont"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 28, (Brush)FindResource("OnAccentBrush"), 1);
            dc.DrawText(glyph, new Point((48 - glyph.Width) / 2, (48 - glyph.Height) / 2));
        }
        var image = new RenderTargetBitmap(48, 48, 96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        image.Freeze();
        return image;
    }

    /// <summary>Ingrandita, Windows fa uscire i bordi dallo schermo: si rientra di altrettanto.</summary>
    private void FitMaximized()
    {
        var border = SystemParameters.WindowResizeBorderThickness;
        _frame.Padding = WindowState == WindowState.Maximized ? new Thickness(border.Left + 4, border.Top + 4, border.Right + 4, border.Bottom + 4) : default;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static extern IntPtr DefWindowProc(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    private IntPtr OnMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int setText = 0x0C, setIcon = 0x80;
        if (message is setText or setIcon)
        {
            // WindowChrome nasconderebbe la finestra per un istante, e NovaShell la crederebbe chiusa. Vale perché questo gancio
            // è stato messo dopo il suo, quindi viene chiamato prima
            handled = true;
            return DefWindowProc(window, message, wParam, lParam);
        }
        const int deviceChange = 0x219, arrived = 0x8000, removed = 0x8004;
        if (message == deviceChange && (int)wParam is arrived or removed) _side.RefreshDrives();
        return IntPtr.Zero;
    }

    private static bool ShowsHidden()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
        return key?.GetValue("Hidden") is 1;
    }

    private void OnClosed()
    {
        _closed = true;
        Theme.Changed -= OnTheme;
        _load.Cancel();
        _search?.Cancel();
        _watcher?.Dispose();
        _notice?.Stop();
        _preview.Stop();
        if (WindowState == WindowState.Normal) _views.Size = (ActualWidth, ActualHeight);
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

    private void GoBack()
    {
        if (!_back.TryPop(out var visit)) return;
        _forward.Push(Here());
        _ = Open(visit, Entrance.Back);
    }

    private void GoForward()
    {
        if (!_forward.TryPop(out var visit)) return;
        _back.Push(Here());
        _ = Open(visit, Entrance.Deeper);
    }

    private void GoUp()
    {
        if (Path.GetDirectoryName(_folder) is not { Length: > 0 } parent) return;
        Go(parent, Entrance.Back, select: _folder);
    }

    private FolderView CurrentView => _views[_folder];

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
        string name = SidePane.NameOf(_folder);
        Title = name;
        BuildPath(animate: true);
        _side.Mark(_folder);
        (_backButton.IsEnabled, _backButton.Opacity) = _back.Count > 0 ? (true, 1) : (false, 0.35);
        (_forwardButton.IsEnabled, _forwardButton.Opacity) = _forward.Count > 0 ? (true, 1) : (false, 0.35);
        bool hasParent = Path.GetDirectoryName(_folder) is { Length: > 0 };
        (_upButton.IsEnabled, _upButton.Opacity) = hasParent ? (true, 1) : (false, 0.35);
        ShowViewIcon();
        SetStatus("");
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
            var list = filter.Length == 0 ? items.ToList() : items.Where(i => i.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase)).ToList();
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
    }

    /// <summary>Rilegge la cartella senza che si noti: cambia solo ciò che è cambiato.</summary>
    private async Task Refresh(IReadOnlyList<string>? select = null)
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
            if (effect != DragDropEffects.None) Receive((string[])e.Data.GetData(DataFormats.FileDrop), folder, effect == DragDropEffects.Move);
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

    private void ShowAddress(bool show)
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

    private void ToggleTiles() => SetView(CurrentView with { Tiles = !CurrentView.Tiles });

    private void ShowViewIcon() => _viewIcon.Text = CurrentView.Tiles ? "" : "";

    private void TogglePreview()
    {
        _views.Preview = !_views.Preview;
        OnSelectionChanged();
    }

    private void SetStatus(string text)
    {
        if (_notice is { IsEnabled: true }) return; // prima si finisce di leggere l'avviso
        _status.Text = text;
    }

    private void ShowCount()
    {
        if (_search != null) return;
        var chosen = _list.Selection;
        string text = _list.Count == 1 ? Lang.T("1 elemento", "1 item") : Lang.T($"{_list.Count:N0} elementi", $"{_list.Count:N0} items");
        if (chosen.Count > 0)
        {
            long size = chosen.Sum(i => i.Size);
            text += Lang.T(chosen.Count == 1 ? ", 1 scelto" : $", {chosen.Count:N0} scelti", $", {chosen.Count:N0} selected") + (size > 0 ? $" ({FileIcons.SizeText(size)})" : "");
        }
        SetStatus(text);
    }

    /// <summary>Qualcosa da sapere: resta qualche secondo al posto del conteggio.</summary>
    private void Notice(string text)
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

    // ---------- Pannelli ----------

    private void OnSelectionChanged()
    {
        var chosen = _list.Selection;
        bool preview = _views.Preview && chosen.Count > 0 && ActualWidth > 760;
        if (preview) _preview.Show(chosen);
        else _preview.Stop();
        if (preview != _previewOpen)
        {
            _previewOpen = preview;
            Slide(_previewDrawer, preview, () => { if (!_previewOpen) _preview.Clear(); });
            _list.ResizeTo(preview ? PreviewWidth : 0);
            _actionsDrawer.Margin = new Thickness(0, 0, preview ? PreviewWidth : 0, 0);
        }
        ShowActions(chosen);
        ShowCount();
    }

    private void ShowActions(IReadOnlyList<FileItem> chosen)
    {
        bool open = chosen.Count > 0 || _hasClip;
        if (open)
        {
            _buttons.Children.Clear();
            if (chosen.Count > 0)
            {
                _buttons.Children.Add(Tool("", Lang.T("Copia (Ctrl+C)", "Copy (Ctrl+C)"), () => CopySelection(cut: false), 15));
                _buttons.Children.Add(Tool("", Lang.T("Taglia (Ctrl+X)", "Cut (Ctrl+X)"), () => CopySelection(cut: true), 15));
            }
            if (_hasClip) _buttons.Children.Add(Tool("", Lang.T("Incolla qui (Ctrl+V)", "Paste here (Ctrl+V)"), Paste, 15));
            if (chosen.Count == 1) _buttons.Children.Add(Tool("", Lang.T("Rinomina (F2)", "Rename (F2)"), RenameSelection, 15));
            if (chosen.Count > 0)
            {
                _buttons.Children.Add(Tool("", Lang.T("Elimina (Canc)", "Delete (Del)"), () => DeleteSelection(permanently: false), 15));
                _buttons.Children.Add(Tool("", Lang.T("Altro", "More"), () => ShowMenu(), 15));
            }
            foreach (Button button in _buttons.Children)
            {
                (button.Width, button.Height) = (42, 40);
                button.Margin = new Thickness(3, 0, 3, 0);
            }
            _actionsDrawer.Width = _buttons.Children.Count * 48 + 24 + 2 * DrawerPanel.Radius;
        }
        if (open == _actionsOpen) return;
        _actionsOpen = open;
        Slide(_actionsDrawer, open);
    }

    private static void Slide(DrawerPanel drawer, bool open, Action? done = null)
    {
        drawer.IsHitTestVisible = open;
        Motion.To(drawer, DrawerPanel.ProgressProperty, open ? 1 : 0, open ? 420 : 220, open ? Motion.Pop : Motion.Leave, done: done);
    }

    private void CheckClipboard()
    {
        bool has = FileClipboard.HasFiles;
        if (has == _hasClip) return;
        _hasClip = has;
        if (!has) _list.SetCut([]);
        ShowActions(_list.Selection);
    }
}
