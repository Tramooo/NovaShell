using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using NovaShell.Controls;
using NovaShell.Services;

namespace NovaShell.Files;

/// <summary>Da che parte arriva il contenuto di una cartella appena aperta.</summary>
public enum Entrance { Deeper, Back, Elsewhere }

/// <summary>
/// L'elenco dei file. Crea solo le righe che si vedono e le sposta a mano: così filtrando, ordinando o eliminando
/// ognuna scivola al suo posto, e con ventimila file costa come con venti.
/// </summary>
public sealed partial class FileList : Grid
{
    private const double HeaderHeight = 30, BottomRoom = 72, MoveTime = 300, MostMoving = 120;

    public static readonly DependencyProperty OffsetProperty = DependencyProperty.Register(nameof(Offset), typeof(double), typeof(FileList),
        new PropertyMetadata(0.0, (d, _) => ((FileList)d).OnScrolled()));

    private readonly Columns _columns = new();
    private readonly Grid _view = new() { ClipToBounds = true, Background = Brushes.Transparent, Focusable = true, FocusVisualStyle = null, AllowDrop = true };
    private readonly TranslateTransform _scroll = new();
    private readonly ScrollBar _bar;
    private readonly Canvas _header = new() { Height = HeaderHeight, Margin = new Thickness(8, 6, 8, 0), ClipToBounds = true };
    private readonly StackPanel _message = new() { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };

    private Canvas _rows = new();
    private Border _highlight = new();
    private TranslateTransform _highlightPlace = new();
    private Dictionary<string, RowView> _views = new(StringComparer.OrdinalIgnoreCase);

    private List<FileItem> _items = new();
    private Dictionary<string, int> _indexes = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _selected = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _cut = new(StringComparer.OrdinalIgnoreCase);
    private string? _focus, _anchor;
    private double _target; // dove sta andando lo scorrimento
    private bool _updatingBar;

    public FileList()
    {
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());
        _bar = new ScrollBar
        {
            Style = (Style)FindResource("SlimScrollBar"), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 4, 3, 20), Minimum = 0,
        };
        _bar.ValueChanged += (_, e) => { if (!_updatingBar) ScrollTo(e.NewValue, smooth: false); };

        SetRow(_view, 1);
        Children.Add(_header);
        Children.Add(_view);
        _view.Children.Add(_message);
        _view.Children.Add(_marquee);
        _view.Children.Add(_bar);
        NewLayer();
        ListenToMouse();

        _view.SizeChanged += (_, _) => Relayout(0);
        Loaded += (_, _) => Theme.Changed += Repaint;
        Unloaded += (_, _) => Theme.Changed -= Repaint;
    }

    public event Action? SelectionChanged;
    public event Action<SortBy>? SortRequested;

    /// <summary>La cartella mostrata, dove finiscono i file lasciati nel vuoto.</summary>
    public string Folder { get; set; } = "";
    public FolderView View { get; private set; } = new();
    public int Count => _items.Count;

    private double Offset => (double)GetValue(OffsetProperty);
    public double Scrolled => _target;

    public IReadOnlyList<FileItem> Selection => _selected.Count == 0 ? [] : _items.Where(i => _selected.Contains(i.Path)).ToList();

    public void TakeFocus() => _view.Focus();

    // ---------- Contenuto ----------

    private void NewLayer()
    {
        _rows = new Canvas { RenderTransform = _scroll, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        _highlightPlace = new TranslateTransform();
        _highlight = new Border { CornerRadius = new CornerRadius(14), RenderTransform = _highlightPlace, Opacity = 0, IsHitTestVisible = false };
        _highlight.SetResourceReference(Border.BackgroundProperty, "ContainerHighBrush");
        _rows.Children.Add(_highlight);
        _views = new(StringComparer.OrdinalIgnoreCase);
        _view.Children.Insert(0, _rows);
    }

    /// <summary>Il vecchio contenuto se ne va subito: il nuovo entra con <see cref="Show"/> appena è pronto.</summary>
    public void Leave(Entrance entrance)
    {
        EndRename(keep: false);
        var old = _rows;
        foreach (var row in _views.Values) row.Retire();
        // Fermo dov'è, anche se la nuova cartella parte dall'inizio
        var place = new TranslateTransform(0, _scroll.Y);
        old.RenderTransform = place;
        old.IsHitTestVisible = false;
        _hovered = _dropTarget = null;
        NewLayer();
        if (entrance != Entrance.Elsewhere) Motion.To(place, TranslateTransform.XProperty, entrance == Entrance.Deeper ? -50 : 50, 130);
        Motion.To(old, OpacityProperty, 0, 110, done: () => _view.Children.Remove(old));
        _items = new();
        _indexes.Clear();
        _selected.Clear();
        (_focus, _anchor) = (null, null);
        ShowMessage(null);
        SelectionChanged?.Invoke();
    }

    /// <summary>Una cartella nuova: le righe entrano una dopo l'altra.</summary>
    public void Show(List<FileItem> items, FolderView view, Entrance entrance, double scroll = 0)
    {
        SetItems(items);
        SetView(view);
        Place(scroll);
        Relayout(0);
        int order = 0;
        var from = entrance switch { Entrance.Deeper => new Vector(60, 0), Entrance.Back => new Vector(-60, 0), _ => new Vector(0, 26) };
        foreach (var row in _views.Values.OrderBy(r => r.Target.Y).ThenBy(r => r.Target.X)) row.EnterFrom(from, 50 + 22 * Math.Min(order++, 12)); // prima se ne vanno le vecchie
    }

    /// <summary>La stessa cartella con qualcosa di diverso: chi resta scivola al suo posto.</summary>
    public void Update(List<FileItem> items, FolderView view)
    {
        bool restyled = view.Tiles != View.Tiles;
        int before = _selected.Count;
        string? focus = _focus;
        int at = focus != null && _indexes.TryGetValue(focus, out int i) ? i : -1;

        SetItems(items);
        _selected.RemoveWhere(p => !_indexes.ContainsKey(p));
        if (focus != null && !_indexes.ContainsKey(focus)) _focus = _anchor = at >= 0 && items.Count > 0 ? items[Math.Min(at, items.Count - 1)].Path : null;
        SetView(view);
        if (restyled)
        {
            EndRename(keep: false);
            foreach (var row in _views.Values) row.Retire();
            _view.Children.Remove(_rows);
            NewLayer();
            Place(0);
            Relayout(0);
            foreach (var row in _views.Values) Motion.To(row, OpacityProperty, 1, 200, from: 0);
            if (_focus != null) Reveal(_focus, smooth: false);
        }
        else Relayout(MoveTime);
        if (_selected.Count != before) SelectionChanged?.Invoke();
    }

    private void SetItems(List<FileItem> items)
    {
        _items = items;
        _indexes = new Dictionary<string, int>(items.Count, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < items.Count; i++) _indexes[items[i].Path] = i;
    }

    private void SetView(FolderView view)
    {
        if (view == View && _header.Children.Count > 0) return;
        View = view;
        BuildHeader();
    }

    private void Repaint()
    {
        foreach (var row in _views.Values) row.InvalidateVisual();
    }

    public void SetCut(IEnumerable<string> paths)
    {
        _cut = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        foreach (var (path, row) in _views) row.IsCut = _cut.Contains(path);
    }

    /// <summary>Testo al centro quando non c'è altro da mostrare, con un pulsante se si può rimediare.</summary>
    public void ShowMessage(string? text, string? button = null, Action? action = null)
    {
        _message.Children.Clear();
        if (text == null) return;
        var label = Ui.Text(text, 13, "SubtleTextBrush");
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.TextWrapping = TextWrapping.Wrap;
        label.TextAlignment = TextAlignment.Center;
        label.MaxWidth = 360;
        _message.Children.Add(label);
        if (button != null)
        {
            var retry = Ui.Button(Ui.Text(button, 12), () => action?.Invoke());
            retry.Margin = new Thickness(0, 14, 0, 0);
            retry.Padding = new Thickness(16, 8, 16, 8);
            retry.HorizontalAlignment = HorizontalAlignment.Center;
            retry.SetResourceReference(Control.BackgroundProperty, "ContainerHighBrush");
            _message.Children.Add(retry);
        }
        Motion.To(_message, OpacityProperty, 1, 200, from: 0);
    }

    // ---------- Posizioni ----------

    private double RoomWidth => Math.Max(0, _view.ActualWidth - 20);
    private int PerLine => View.Tiles ? Math.Max(1, (int)(RoomWidth / RowView.TileWidth)) : 1;
    private double LineHeight => View.Tiles ? RowView.TileHeight + 4 : RowView.RowHeight + 2;
    private double ContentHeight => Math.Ceiling(_items.Count / (double)PerLine) * LineHeight + BottomRoom;
    private double MostScroll => Math.Max(0, ContentHeight - _view.ActualHeight);

    private Point PlaceOf(int index)
    {
        if (!View.Tiles) return new Point(8, 4 + index * LineHeight);
        int line = PerLine;
        double gap = (RoomWidth - line * RowView.TileWidth) / line;
        return new Point(8 + gap / 2 + index % line * (RowView.TileWidth + gap), 4 + index / line * LineHeight);
    }

    private (int first, int last) Visible(double offset)
    {
        int first = (int)(offset / LineHeight) - 1, lines = (int)(_view.ActualHeight / LineHeight) + 3;
        return (Math.Max(0, first * PerLine), Math.Min(_items.Count, (first + lines) * PerLine) - 1);
    }

    /// <param name="milliseconds">Quanto ci mettono le righe ad arrivare al loro posto; 0 = subito.</param>
    private void Relayout(double milliseconds)
    {
        if (_view.ActualWidth <= 0 || _view.ActualHeight <= 0) return;
        double widthBefore = _columns.Width;
        _columns.Fit(RoomWidth);
        foreach (FrameworkElement button in _header.Children) PlaceHeader(button);
        if (_target > MostScroll)
        {
            if (milliseconds > 0) ScrollTo(MostScroll, smooth: true);
            else Place(MostScroll);
        }
        Realize(milliseconds, repaint: widthBefore != _columns.Width);
        MoveHighlight(milliseconds);
        UpdateBar();
    }

    /// <summary>Crea le righe diventate visibili, toglie le altre e le manda tutte al loro posto.</summary>
    private void Realize(double milliseconds, bool repaint = false)
    {
        var (first, last) = Visible(Offset);
        if (_target != Offset && Math.Abs(_target - Offset) < 3 * _view.ActualHeight)
        {
            var (f, l) = Visible(_target); // anche quelle verso cui si sta scorrendo
            (first, last) = (Math.Min(first, f), Math.Max(last, l));
        }

        foreach (var (path, row) in _views.ToList())
        {
            bool exists = _indexes.TryGetValue(path, out int index);
            if (exists && index >= first && index <= last) continue;
            _views.Remove(path);
            row.Retire();
            if (_hovered == row) _hovered = null;
            row.IsHitTestVisible = false;
            var layer = _rows;
            if (milliseconds <= 0) layer.Children.Remove(row);
            else if (exists) // ancora nella cartella ma fuori vista: ci scivola e sparisce
            {
                row.MoveTo(PlaceOf(index < first ? Math.Max(0, first - PerLine) : Math.Min(_items.Count - 1, last + PerLine)), milliseconds);
                Motion.To(row, OpacityProperty, 0, milliseconds * 0.7, done: () => layer.Children.Remove(row));
            }
            else Motion.To(row, OpacityProperty, 0, 160, Motion.Leave, done: () => layer.Children.Remove(row));
        }

        bool many = last - first > MostMoving; // troppe miniature insieme: arrivano senza viaggio
        for (int i = first; i <= last; i++)
        {
            var item = _items[i];
            var place = PlaceOf(i);
            if (_views.TryGetValue(item.Path, out var row))
            {
                row.Item = item;
                row.MoveTo(place, many ? 0 : milliseconds);
                if (repaint)
                {
                    row.InvalidateMeasure();
                    row.InvalidateVisual();
                }
            }
            else
            {
                row = new RowView(item, _columns, View.Tiles) { IsCut = _cut.Contains(item.Path) };
                row.MoveTo(place, 0);
                _views[item.Path] = row;
                _rows.Children.Add(row);
                if (milliseconds > 0) Motion.To(row, OpacityProperty, 1, milliseconds, from: 0);
            }
            row.IsSelected = _selected.Count > 1 && _selected.Contains(item.Path);
        }
    }

    private void OnScrolled()
    {
        _scroll.Y = -Math.Round(Offset);
        if (_view.ActualHeight > 0) Realize(0);
        UpdateBar();
    }

    private void UpdateBar()
    {
        _updatingBar = true;
        _bar.Maximum = MostScroll;
        _bar.ViewportSize = Math.Max(0, _view.ActualHeight);
        _bar.LargeChange = Math.Max(1, _view.ActualHeight);
        _bar.Value = Offset;
        _bar.Visibility = MostScroll > 0 ? Visibility.Visible : Visibility.Hidden;
        _updatingBar = false;
    }

    private void Place(double offset)
    {
        _target = Math.Max(0, offset);
        Motion.Set(this, OffsetProperty, _target);
    }

    public void ScrollToTop() => ScrollTo(0, smooth: false);

    private void ScrollTo(double offset, bool smooth)
    {
        offset = Math.Clamp(offset, 0, MostScroll);
        if (offset == _target && (smooth || offset == Offset)) return;
        _target = offset;
        if (smooth) Motion.To(this, OffsetProperty, offset, 180);
        else Motion.Set(this, OffsetProperty, offset);
    }

    private void Reveal(string path, bool smooth)
    {
        if (!_indexes.TryGetValue(path, out int index) || _view.ActualHeight <= 0) return;
        double top = PlaceOf(index).Y - 4, bottom = top + LineHeight + (_selected.Count > 0 ? 56 : 8); // i comandi in basso non devono coprirlo
        if (top < _target) ScrollTo(top, smooth);
        else if (bottom > _target + _view.ActualHeight) ScrollTo(bottom - _view.ActualHeight, smooth);
    }

    /// <summary>L'anteprima si apre o si chiude: la larghezza cambia in un colpo, le colonne ci arrivano scivolando.</summary>
    public void ResizeTo(double rightMargin)
    {
        if (Margin.Right == rightMargin) return;
        double change = rightMargin - Margin.Right;
        Margin = new Thickness(Margin.Left, Margin.Top, rightMargin, Margin.Bottom);
        if (!View.Tiles) Motion.To(_columns.Shift, TranslateTransform.XProperty, 0, 420, from: change);
    }

    // ---------- Intestazione ----------

    private void BuildHeader()
    {
        _header.Children.Clear();
        foreach (var (by, text) in new[] { (SortBy.Name, Lang.T("Nome", "Name")), (SortBy.Date, Lang.T("Data", "Date")), (SortBy.Type, Lang.T("Tipo", "Type")), (SortBy.Size, Lang.T("Peso", "Size")) })
        {
            bool current = View.Sort == by;
            var content = new StackPanel { Orientation = Orientation.Horizontal, Children = { Ui.Text(text, 11.5, current ? "AccentBrush" : "SubtleTextBrush") } };
            if (current)
            {
                var arrow = Ui.Icon("", 8);
                arrow.Margin = new Thickness(6, 0, 0, 0);
                arrow.RenderTransformOrigin = new Point(0.5, 0.5);
                arrow.RenderTransform = new RotateTransform(View.Descending ? 180 : 0);
                content.Children.Add(arrow);
            }
            var button = Ui.Button(content, () => SortRequested?.Invoke(by));
            button.Padding = new Thickness(8, 4, 8, 4);
            button.Tag = by;
            button.Focusable = false;
            if (by != SortBy.Name) button.RenderTransform = _columns.Shift;
            _header.Children.Add(button);
            button.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            PlaceHeader(button);
        }
    }

    private void PlaceHeader(FrameworkElement button)
    {
        var by = (SortBy)button.Tag;
        bool tiles = View.Tiles;
        button.Visibility = tiles || by is SortBy.Name or SortBy.Size || (by == SortBy.Date ? _columns.ShowsDate : _columns.ShowsType)
            ? Visibility.Visible : Visibility.Collapsed;
        // Con le miniature non ci sono colonne: i pulsanti stanno in fila a sinistra
        Canvas.SetLeft(button, tiles ? 4 + (int)by * 78 : by switch
        {
            SortBy.Name => Columns.Padding + 32,
            SortBy.Date => _columns.DateStart - 8,
            SortBy.Type => _columns.TypeStart - 8,
            _ => _columns.SizeEnd - button.DesiredSize.Width + 8,
        });
    }

    // ---------- Selezione ----------

    private void MoveHighlight(double milliseconds)
    {
        string? only = _selected.Count == 1 ? _selected.First() : null;
        if (only == null || !_indexes.TryGetValue(only, out int index))
        {
            Motion.To(_highlight, OpacityProperty, 0, 120);
            return;
        }
        var place = PlaceOf(index);
        (_highlight.Width, _highlight.Height) = View.Tiles ? (RowView.TileWidth, RowView.TileHeight) : (_columns.Width, RowView.RowHeight);
        if (_highlight.Opacity < 0.1 || milliseconds <= 0)
        {
            Motion.Set(_highlightPlace, TranslateTransform.XProperty, place.X);
            Motion.Set(_highlightPlace, TranslateTransform.YProperty, place.Y);
        }
        else
        {
            Motion.To(_highlightPlace, TranslateTransform.XProperty, place.X, milliseconds);
            Motion.To(_highlightPlace, TranslateTransform.YProperty, place.Y, milliseconds);
        }
        Motion.To(_highlight, OpacityProperty, 1, 120);
    }

    private void OnSelected(bool quick = false)
    {
        foreach (var (path, row) in _views) row.IsSelected = _selected.Count > 1 && _selected.Contains(path);
        MoveHighlight(quick ? 0 : 260);
        SelectionChanged?.Invoke();
    }

    public void Select(IEnumerable<string> paths, bool reveal = true)
    {
        _selected.Clear();
        foreach (string path in paths)
            if (_indexes.TryGetValue(path, out int index)) _selected.Add(_items[index].Path);
        _focus = _anchor = _selected.FirstOrDefault();
        if (reveal && _focus != null) Reveal(_focus, smooth: true);
        OnSelected();
    }

    public void SelectAll()
    {
        foreach (var item in _items) _selected.Add(item.Path);
        OnSelected();
    }

    public void ClearSelection()
    {
        if (_selected.Count == 0) return;
        _selected.Clear();
        OnSelected();
    }

    private void SelectRange(string to)
    {
        if (_anchor == null || !_indexes.TryGetValue(_anchor, out int a) || !_indexes.TryGetValue(to, out int b)) return;
        _selected.Clear();
        for (int i = Math.Min(a, b); i <= Math.Max(a, b); i++) _selected.Add(_items[i].Path);
    }

    /// <summary>Frecce, Inizio, Fine, Pagina. Falso se il tasto non serve qui.</summary>
    public bool OnKey(Key key, bool extend, bool repeated)
    {
        int line = PerLine, page = Math.Max(1, (int)(_view.ActualHeight / LineHeight) - 1) * line;
        int step = key switch
        {
            Key.Up => -line, Key.Down => line, Key.PageUp => -page, Key.PageDown => page,
            Key.Left when View.Tiles => -1, Key.Right when View.Tiles => 1,
            Key.Home => -_items.Count - 1, Key.End => _items.Count + 1,
            _ => 0,
        };
        if (step == 0) return false;
        if (_items.Count == 0) return true;
        int now = _focus != null && _indexes.TryGetValue(_focus, out int at) ? at : -1;
        int next = now >= 0 ? Math.Clamp(now + step, 0, _items.Count - 1) : key is Key.End or Key.Up ? _items.Count - 1 : 0;
        _focus = _items[next].Path;
        if (extend && _anchor != null) SelectRange(_focus);
        else
        {
            _selected.Clear();
            _selected.Add(_focus);
            _anchor = _focus;
        }
        Reveal(_focus, smooth: !repeated);
        OnSelected(quick: repeated); // tenendo premuto, l'evidenza non deve restare indietro
        return true;
    }
}
