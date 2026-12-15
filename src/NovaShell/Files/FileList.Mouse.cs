using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.IO.Path;

namespace NovaShell.Files;

// Clic, riquadro di selezione, trascinamento e nome da cambiare
public sealed partial class FileList
{
    private readonly Rectangle _marquee = new()
    {
        RadiusX = 8, RadiusY = 8, StrokeThickness = 1.5, Visibility = Visibility.Collapsed, IsHitTestVisible = false,
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
    };

    private RowView? _hovered, _dropTarget;
    private Point _pressed, _marqueeStart;
    private bool _mayDrag, _selectOnRelease, _selecting;
    private HashSet<string> _beforeMarquee = new();
    private TextBox? _rename;
    private FileItem? _renaming;

    public event Action<FileItem>? Opened;
    /// <summary>Tasto centrale su una cartella.</summary>
    public event Action<FileItem>? OpenedAside;
    public event Action? MenuRequested;
    public event Action<FileItem, string>? Renamed;
    /// <summary>File lasciati qui: percorsi, cartella di arrivo, se spostarli.</summary>
    public event Action<IReadOnlyList<string>, string, bool>? Dropped;

    private void ListenToMouse()
    {
        _marquee.SetResourceReference(Shape.FillProperty, "HoverBrush");
        _marquee.SetResourceReference(Shape.StrokeProperty, "AccentBrush");
        _view.MouseLeftButtonDown += OnLeftDown;
        _view.MouseLeftButtonUp += OnLeftUp;
        _view.MouseMove += OnMouseMove;
        _view.MouseLeave += (_, _) => Hover(null);
        _view.MouseRightButtonUp += OnRightUp;
        _view.MouseDown += OnMiddleDown;
        _view.MouseWheel += (_, e) =>
        {
            EndRename(keep: true);
            ScrollTo(_target - e.Delta * 0.9, smooth: true);
        };
        _view.DragOver += OnDragOver;
        _view.DragLeave += (_, _) => MarkDrop(null);
        _view.Drop += OnDrop;
    }

    private RowView? RowAt(Point point)
    {
        for (var hit = _view.InputHitTest(point) as DependencyObject; hit != null && hit != _view; hit = VisualTreeHelper.GetParent(hit))
            if (hit is RowView row) return row;
        return null;
    }

    /// <summary>Su barra di scorrimento, pulsante del messaggio e casella del nome il clic non riguarda i file.</summary>
    private bool OnControl => _bar.IsMouseOver || (_message.IsMouseOver && _message.Children.Count > 1) || _rename?.IsMouseOver == true;

    private void Hover(RowView? row)
    {
        if (_hovered == row) return;
        if (_hovered != null) _hovered.IsHovered = false;
        _hovered = row;
        if (row != null) row.IsHovered = true;
    }

    private void OnLeftDown(object sender, MouseButtonEventArgs e)
    {
        if (OnControl) return;
        EndRename(keep: true);
        _view.Focus();
        _pressed = e.GetPosition(_view);
        var row = RowAt(_pressed);
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control), shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        if (row == null)
        {
            _beforeMarquee = ctrl ? new(_selected, StringComparer.OrdinalIgnoreCase) : new();
            if (!ctrl) ClearSelection();
            _selecting = true;
            _marqueeStart = new Point(_pressed.X, _pressed.Y + Offset);
            _view.CaptureMouse();
            return;
        }
        string path = row.Item.Path;
        if (e.ClickCount == 2 && !ctrl && !shift)
        {
            _mayDrag = false;
            Opened?.Invoke(row.Item);
            return;
        }
        _mayDrag = true;
        _selectOnRelease = false;
        if (shift && _anchor != null) SelectRange(path);
        else if (ctrl)
        {
            if (!_selected.Remove(path)) _selected.Add(path);
            _anchor = path;
        }
        else if (_selected.Contains(path))
        {
            _selectOnRelease = _selected.Count > 1; // forse si trascina tutto il gruppo: si decide al rilascio
            return;
        }
        else
        {
            _selected.Clear();
            _selected.Add(path);
            _anchor = path;
        }
        _focus = path;
        OnSelected();
    }

    private void OnLeftUp(object sender, MouseButtonEventArgs e)
    {
        if (_selecting)
        {
            _selecting = false;
            _marquee.Visibility = Visibility.Collapsed;
            _view.ReleaseMouseCapture();
            return;
        }
        if (_selectOnRelease && RowAt(e.GetPosition(_view)) is { } row) Select([row.Item.Path], reveal: false);
        _mayDrag = _selectOnRelease = false;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        var point = e.GetPosition(_view);
        if (_selecting)
        {
            DragMarquee(point);
            return;
        }
        if (_mayDrag && e.LeftButton == MouseButtonState.Pressed)
        {
            if (Math.Abs(point.X - _pressed.X) < 6 && Math.Abs(point.Y - _pressed.Y) < 6) return;
            _mayDrag = _selectOnRelease = false;
            Hover(null);
            var paths = Selection.Select(i => i.Path).ToList();
            if (paths.Count > 0)
                DragDrop.DoDragDrop(_view, FileClipboard.DataFor(paths), DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
            return;
        }
        Hover(OnControl ? null : RowAt(point));
    }

    private void DragMarquee(Point point)
    {
        if (point.Y < 0) ScrollTo(_target + point.Y * 0.4, smooth: false);
        else if (point.Y > _view.ActualHeight) ScrollTo(_target + (point.Y - _view.ActualHeight) * 0.4, smooth: false);
        var area = new Rect(_marqueeStart, new Point(point.X, point.Y + Offset));
        if (area.Width < 4 && area.Height < 4) return;
        _marquee.Visibility = Visibility.Visible;
        _marquee.Margin = new Thickness(area.X, area.Y - Offset, 0, 0);
        (_marquee.Width, _marquee.Height) = (area.Width, area.Height);

        int first = Math.Max(0, ((int)(area.Top / LineHeight) - 1) * PerLine), last = Math.Min(_items.Count, ((int)(area.Bottom / LineHeight) + 1) * PerLine);
        var size = View.Tiles ? new Size(RowView.TileWidth, RowView.TileHeight) : new Size(_columns.Width, RowView.RowHeight);
        var now = new HashSet<string>(_beforeMarquee, StringComparer.OrdinalIgnoreCase);
        for (int i = first; i < last; i++)
            if (area.IntersectsWith(new Rect(PlaceOf(i), size))) now.Add(_items[i].Path);
        if (now.SetEquals(_selected)) return;
        _selected.Clear();
        _selected.UnionWith(now);
        _focus = _anchor = _selected.FirstOrDefault();
        OnSelected(quick: true);
    }

    private void OnRightUp(object sender, MouseButtonEventArgs e)
    {
        if (OnControl) return;
        EndRename(keep: true);
        _view.Focus();
        var row = RowAt(e.GetPosition(_view));
        if (row == null) ClearSelection();
        else if (!_selected.Contains(row.Item.Path)) Select([row.Item.Path], reveal: false);
        e.Handled = true;
        MenuRequested?.Invoke();
    }

    private void OnMiddleDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && RowAt(e.GetPosition(_view)) is { Item.IsFolder: true } row) OpenedAside?.Invoke(row.Item);
    }

    // ---------- Trascinare ----------

    private void MarkDrop(RowView? row)
    {
        if (_dropTarget == row) return;
        if (_dropTarget != null) _dropTarget.IsDropTarget = false;
        _dropTarget = row;
        if (row != null) row.IsDropTarget = true;
    }

    /// <summary>Come in Windows: sullo stesso disco sposta, su un altro copia; Ctrl e Shift decidono.</summary>
    internal static DragDropEffects EffectFor(DragEventArgs e, string folder)
    {
        if (folder.Length == 0 || e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files) return DragDropEffects.None;
        // Una cartella non può finire dentro a sé stessa
        if (files.Any(f => FolderViews.Same(f, folder) || folder.StartsWith(Path.TrimEndingDirectorySeparator(f) + "\\", StringComparison.OrdinalIgnoreCase)))
            return DragDropEffects.None;
        bool ctrl = e.KeyStates.HasFlag(DragDropKeyStates.ControlKey), shift = e.KeyStates.HasFlag(DragDropKeyStates.ShiftKey);
        bool here = files.All(f => FolderViews.Same(Path.GetDirectoryName(f) ?? "", folder));
        if (here && !ctrl) return DragDropEffects.None;
        bool move = !ctrl && (shift || string.Equals(Path.GetPathRoot(files[0]), Path.GetPathRoot(folder), StringComparison.OrdinalIgnoreCase));
        var wanted = move ? DragDropEffects.Move : DragDropEffects.Copy;
        return e.AllowedEffects.HasFlag(wanted) ? wanted : e.AllowedEffects & DragDropEffects.Copy;
    }

    private (RowView? row, string folder) DropPlace(DragEventArgs e) =>
        RowAt(e.GetPosition(_view)) is { Item.IsFolder: true } row ? (row, row.Item.Path) : (null, Folder);

    private void OnDragOver(object sender, DragEventArgs e)
    {
        var (row, folder) = DropPlace(e);
        e.Effects = EffectFor(e, folder);
        MarkDrop(e.Effects == DragDropEffects.None ? null : row);
        double y = e.GetPosition(_view).Y;
        if (y < 30) ScrollTo(_target - 14, smooth: false);
        else if (y > _view.ActualHeight - 30) ScrollTo(_target + 14, smooth: false);
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        var (_, folder) = DropPlace(e);
        var effect = EffectFor(e, folder);
        MarkDrop(null);
        e.Handled = true;
        // Lo spostamento lo facciamo noi: a chi ha dato i file si dice «copia», o li cancellerebbe anche lui
        e.Effects = effect == DragDropEffects.None ? DragDropEffects.None : DragDropEffects.Copy;
        if (effect != DragDropEffects.None) Dropped?.Invoke((string[])e.Data.GetData(DataFormats.FileDrop), folder, effect == DragDropEffects.Move);
    }

    // ---------- Rinominare ----------

    public bool IsRenaming => _rename != null;

    public void BeginRename(FileItem item)
    {
        EndRename(keep: false);
        Reveal(item.Path, smooth: false);
        if (!_views.TryGetValue(item.Path, out var row)) return;
        _renaming = item;
        var box = _rename = FilesWindow.Box("SurfaceBrush");
        box.Text = item.Name;
        box.FontSize = 13;
        box.Width = View.Tiles ? RowView.TileWidth : Math.Max(160, _columns.NameEnd - Columns.Padding - 34);
        if (View.Tiles) box.TextAlignment = TextAlignment.Center;
        Canvas.SetLeft(box, row.Target.X + (View.Tiles ? 0 : Columns.Padding + 30));
        Canvas.SetTop(box, row.Target.Y + (View.Tiles ? RowView.TileHeight - 46 : 5));
        Panel.SetZIndex(box, 10);
        box.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Escape)) return;
            e.Handled = true;
            EndRename(keep: e.Key == Key.Enter);
        };
        box.LostKeyboardFocus += (_, _) => EndRename(keep: true);
        _rows.Children.Add(box);
        box.Focus();
        // Come in Windows: si seleziona il nome, non l'estensione
        box.Select(0, item.IsFolder ? item.Name.Length : Path.GetFileNameWithoutExtension(item.Name).Length);
    }

    private void EndRename(bool keep)
    {
        if (_rename is not { } box || _renaming is not { } item) return;
        (_rename, _renaming) = (null, null);
        string name = box.Text.Trim();
        if (box.IsKeyboardFocusWithin) _view.Focus();
        (box.Parent as Canvas)?.Children.Remove(box);
        if (keep && name.Length > 0 && name != item.Name) Renamed?.Invoke(item, name);
    }
}
