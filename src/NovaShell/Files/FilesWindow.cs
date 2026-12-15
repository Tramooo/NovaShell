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
    private const double LeastBeside = 640; // sotto, due elenchi affiancati non si leggono

    private readonly FolderViews _views;
    private readonly Action<string> _openAnother;
    private readonly FileActions _actions;
    private readonly SidePane _side;
    private readonly Grid _panes = new();
    private readonly StackPanel _tools;
    private readonly Border _frame;
    private readonly FilePane _first;
    private FilePane? _second;
    private FilePane _pane; // quello su cui agiscono tasti e menu
    private bool _hasClip, _sideBySide, _previewShown, _closed;

    /// <param name="openAnother">Apre una cartella in un'altra finestra.</param>
    public FilesWindow(FolderViews views, Action<string> openAnother)
    {
        (_views, _openAnother) = (views, openAnother);
        Title = Lang.T("File", "Files");
        (Width, Height) = views.Size;
        (MinWidth, MinHeight) = (460, 320);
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
        _side.Chosen += path => _pane!.Go(path, Entrance.Elsewhere);
        _side.ChosenAside += openAnother;
        _side.Dropped += Receive;

        _tools = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Height = 52, Margin = new Thickness(0, 0, 10, 0),
            Children =
            {
                Tool("", Lang.T("Due cartelle insieme (F3)", "Two folders together (F3)"), ToggleSplit),
                Tool("", Lang.T("Anteprima (Alt+P)", "Preview (Alt+P)"), TogglePreview),
                new Border { Width = 10 },
                Tool("", Lang.T("Riduci a icona", "Minimise"), () => WindowState = WindowState.Minimized, 10),
                Tool("", Lang.T("Ingrandisci", "Maximise"), () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized, 10),
                Tool("", Lang.T("Chiudi", "Close"), Close, 10),
            },
        };
        _pane = _first = NewPane(ShowsHidden());
        _panes.Children.Add(_first);
        DockPanel.SetDock(_side, Dock.Left);
        _frame = new Border { Child = new DockPanel { Children = { _side, new Grid { Children = { _panes, _tools } } } } };
        Content = _frame;
        _panes.SizeChanged += (_, _) => ArrangePanes();
        _tools.SizeChanged += (_, _) => ArrangePanes();
        SizeChanged += (_, _) => _side.Visibility = ActualWidth < 700 ? Visibility.Collapsed : Visibility.Visible;

        PreviewKeyDown += OnKeyDown;
        PreviewTextInput += OnTyped;
        MouseDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.XButton1) _pane.GoBack();
            if (e.ChangedButton == MouseButton.XButton2) _pane.GoForward();
        };
        StateChanged += (_, _) => FitMaximized();
        Activated += (_, _) => CheckClipboard();
        Closed += (_, _) => OnClosed();
        Icon = WindowIcon();
        Theme.Changed += OnTheme;
    }

    /// <param name="select">File da scegliere all'arrivo.</param>
    public void Go(string folder, string? select = null) => _pane.Go(folder, Entrance.Elsewhere, select);

    internal static Button Tool(string glyph, string hint, Action click, double size = 13)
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
        const int moved = 0x47;
        if (message == Arrival.PlacedMessage) _place = (wParam, lParam);
        if (_arriving && _place is { } place && (message == moved || message == Arrival.PlacedMessage) && Arrival.IsThere(window, place)) Uncover();
        const int deviceChange = 0x219, arrived = 0x8000, removed = 0x8004;
        if (message == deviceChange && (int)wParam is arrived or removed) _side.RefreshDrives();
        return IntPtr.Zero;
    }

    // ---------- Comparire ----------

    private bool _arriving;
    private (nint left, nint top)? _place; // dove la vuole NovaShell, appena lo dice

    /// <param name="placed">C'è NovaShell, che la metterà al suo posto: finché non l'ha fatto non si vede.</param>
    public void Appear(bool placed)
    {
        var handle = new WindowInteropHelper(this).Handle;
        _arriving = placed; // prima di mostrarla: NovaShell può rispondere mentre si sta ancora aprendo
        if (placed) Arrival.Begin(handle);
        Show();
        if (placed) Later.Run(400, Uncover); // se non risponde si mostra comunque
        Activate();
    }

    private void Uncover()
    {
        if (!_arriving) return;
        _arriving = false;
        if (!_closed) Arrival.End(new WindowInteropHelper(this).Handle);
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
        _first.Close();
        _second?.Close();
        if (WindowState == WindowState.Normal) _views.Size = (ActualWidth, ActualHeight);
    }

    // ---------- Riquadri ----------

    private IEnumerable<FilePane> Panes => _second == null ? [_first] : [_first, _second];
    private FilePane? Other => _second == null ? null : _pane == _first ? _second : _first;

    private FilePane NewPane(bool hidden)
    {
        var pane = new FilePane(_views, hidden);
        pane.Moved += () => { if (pane == _pane) ShowPlace(); };
        pane.SelectionChanged += () => { if (pane == _pane) OnSelectionChanged(); };
        pane.Weighed += (size, counting) => { if (pane == _pane) PreviewHost.ShowWeight(size, counting); };
        pane.Dropped += Receive;
        pane.List.Dropped += Receive;
        pane.List.Opened += item => OpenItem(pane, item);
        pane.List.OpenedAside += item => _openAnother(item.Path);
        pane.List.MenuRequested += () => ShowMenu();
        pane.List.Renamed += (item, name) => Rename(item.Path, name);
        pane.PreviewMouseDown += (_, _) => Use(pane);
        pane.GotKeyboardFocus += (_, _) => Use(pane);
        return pane;
    }

    /// <summary>Da qui in poi tasti e menu valgono per questo riquadro.</summary>
    private void Use(FilePane pane)
    {
        if (pane == _pane || _closed || !Panes.Contains(pane)) return;
        _pane.ShowButtons([]);
        _pane = pane;
        MarkPane();
        ShowPlace();
        OnSelectionChanged();
    }

    private void MarkPane()
    {
        foreach (var pane in Panes) pane.IsMarked = _second != null && pane == _pane;
    }

    private void ShowPlace()
    {
        Title = SidePane.NameOf(_pane.Folder);
        _side.Mark(_pane.Folder);
    }

    /// <summary>Divide in due, o torna a uno tenendo la cartella in uso.</summary>
    private void ToggleSplit()
    {
        if (_second is { } second)
        {
            // Resta sempre il primo: se si stava usando il secondo, il primo va dov'era lui
            string? chosen = second.List.Selection is [var only] ? only.Path : null;
            bool follow = _pane == second && !FolderViews.Same(second.Folder, _first.Folder);
            _second = null;
            _pane = _first;
            second.Close();
            _panes.Children.Remove(second);
            if (follow) _first.Go(second.Folder, Entrance.Elsewhere, chosen);
        }
        else
        {
            var pane = _second = NewPane(_first.ShowsHidden);
            _panes.Children.Add(pane);
            ArrangePanes();
            var move = new TranslateTransform();
            pane.RenderTransform = move;
            Motion.To(move, _sideBySide ? TranslateTransform.XProperty : TranslateTransform.YProperty, 0, 420, Motion.Pop, from: 70);
            Motion.To(pane, OpacityProperty, 1, 200, from: 0);
            // Se è scelta una cartella è probabile che si voglia quella
            pane.Go(_first.List.Selection is [{ IsFolder: true } chosen] ? chosen.Path : _first.Folder, Entrance.Elsewhere);
            Use(pane);
        }
        MarkPane();
        ShowPlace();
        ArrangePanes();
        OnSelectionChanged();
        _pane.List.TakeFocus();
    }

    private void SwitchPane()
    {
        if (Other is not { } other) return;
        Use(other);
        other.List.TakeFocus();
    }

    /// <summary>Affiancati, o uno sopra l'altro se lo spazio è più alto che largo.</summary>
    private void ArrangePanes()
    {
        double width = _panes.ActualWidth, height = _panes.ActualHeight;
        if (width <= 0) return;
        double tools = _tools.ActualWidth + 6;
        _sideBySide = _second != null && width >= LeastBeside && width >= height;
        _first.ToolsRoom = _sideBySide ? 0 : tools;
        _panes.ColumnDefinitions.Clear();
        _panes.RowDefinitions.Clear();
        if (_second == null) return;
        _second.ToolsRoom = _sideBySide ? tools : 0;
        if (_sideBySide)
        {
            // L'anteprima esce dal riquadro di destra: gli si dà lo spazio che gli toglie
            double preview = _previewShown ? FilePane.PreviewWidth : 0;
            _panes.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Floor((width - preview) / 2)) });
            _panes.ColumnDefinitions.Add(new ColumnDefinition());
        }
        else
        {
            _panes.RowDefinitions.Add(new RowDefinition());
            _panes.RowDefinitions.Add(new RowDefinition());
        }
        Grid.SetColumn(_second, _sideBySide ? 1 : 0);
        Grid.SetRow(_second, _sideBySide ? 0 : 1);
    }

    // ---------- Anteprima e comandi ----------

    /// <summary>L'anteprima è una sola: affiancati esce sempre da destra, altrimenti dal riquadro in uso.</summary>
    private FilePane PreviewHost => _sideBySide ? _second! : _pane;

    private void TogglePreview()
    {
        _views.Preview = !_views.Preview;
        OnSelectionChanged();
    }

    private void OnSelectionChanged()
    {
        var chosen = _pane.List.Selection;
        ShowPreview(chosen);
        ShowActions(chosen);
    }

    private void ShowPreview(IReadOnlyList<FileItem> chosen)
    {
        // Accanto all'anteprima devono starci ancora i comandi
        bool fits = _second == null ? ActualWidth > 760 : _panes.ActualWidth > (_sideBySide ? 1100 : 720);
        bool shown = _views.Preview && chosen.Count > 0 && fits;
        if (shown != _previewShown)
        {
            _previewShown = shown;
            ArrangePanes();
        }
        var host = PreviewHost;
        foreach (var pane in Panes) pane.ShowPreview(shown && pane == host ? chosen : null);
        if (shown && _pane.Weight is { } weight) host.ShowWeight(weight.size, weight.counting);
    }

    private void ShowActions(IReadOnlyList<FileItem> chosen)
    {
        var buttons = new List<Button>();
        void Add(string glyph, string hint, Action action) => buttons.Add(Tool(glyph, hint, action, 15));
        if (chosen.Count > 0)
        {
            string towards = _sideBySide ? _pane == _first ? "" : "" : _pane == _first ? "" : "";
            if (Other != null) Add(towards, Lang.T("Copia nell'altra cartella (F5)", "Copy to the other folder (F5)"), () => SendToOther(move: false));
            Add("", Lang.T("Copia (Ctrl+C)", "Copy (Ctrl+C)"), () => CopySelection(cut: false));
            Add("", Lang.T("Taglia (Ctrl+X)", "Cut (Ctrl+X)"), () => CopySelection(cut: true));
        }
        if (_hasClip) Add("", Lang.T("Incolla qui (Ctrl+V)", "Paste here (Ctrl+V)"), Paste);
        if (chosen.Count == 1) Add("", Lang.T("Rinomina (F2)", "Rename (F2)"), RenameSelection);
        if (chosen.Count > 0)
        {
            Add("", Lang.T("Elimina (Canc)", "Delete (Del)"), () => DeleteSelection(permanently: false));
            Add("", Lang.T("Altro", "More"), () => ShowMenu());
        }
        _pane.ShowButtons(buttons);
    }

    private void CheckClipboard()
    {
        bool has = FileClipboard.HasFiles;
        if (has == _hasClip) return;
        _hasClip = has;
        if (!has) foreach (var pane in Panes) pane.List.SetCut([]);
        ShowActions(_pane.List.Selection);
    }
}
