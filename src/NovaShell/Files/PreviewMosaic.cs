using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NovaShell.Controls;

namespace NovaShell.Files;

/// <summary>Gli elementi scelti, piccoli e uno accanto all'altro. Cambiando scelta quelli che restano scivolano al loro nuovo posto.</summary>
internal sealed class PreviewMosaic : Canvas
{
    private const int FewestColumns = 2, MostColumns = 4, PictureSize = 192;
    private const double Gap = 8;

    private readonly Dictionary<string, Cell> _cells = new(StringComparer.OrdinalIgnoreCase);
    private readonly TextBlock _more = Ui.Text("", 15, "SubtleTextBrush", bold: true);
    private IReadOnlyList<FileItem> _items = [];

    public PreviewMosaic()
    {
        Margin = new Thickness(10);
        _more.TextAlignment = TextAlignment.Center;
        Children.Add(_more);
        SizeChanged += (_, _) => Place(moving: false);
    }

    public void Show(IReadOnlyList<FileItem> items)
    {
        _items = items;
        Place(moving: true);
    }

    /// <summary>Non serve più: le miniature in attesa si saltano.</summary>
    public void Retire()
    {
        foreach (var cell in _cells.Values) cell.IsAlive = false;
    }

    private void Place(bool moving)
    {
        if (ActualWidth < 40 || ActualHeight < 40 || _items.Count == 0) return;

        // Il meno fitto che le fa stare tutte; se non basta, l'ultimo posto dice quante ne mancano
        int columns = FewestColumns, rows;
        double side;
        while (true)
        {
            side = Math.Floor((ActualWidth - Gap * (columns - 1)) / columns);
            rows = Math.Max(1, (int)((ActualHeight + Gap) / (side + Gap)));
            if (columns * rows >= _items.Count || columns == MostColumns) break;
            columns++;
        }
        int places = columns * rows, shown = _items.Count <= places ? _items.Count : places - 1;
        int used = (Math.Min(_items.Count, places) + columns - 1) / columns;
        double top = Math.Max(0, (ActualHeight - used * (side + Gap) + Gap) / 2);
        Point At(int index) => new(index % columns * (side + Gap), top + index / columns * (side + Gap));

        var wanted = _items.Take(shown).ToDictionary(i => i.Path, StringComparer.OrdinalIgnoreCase);
        foreach (var (path, cell) in _cells.ToList())
        {
            if (wanted.TryGetValue(path, out var same) && same == cell.Item) continue;
            cell.IsAlive = false;
            _cells.Remove(path);
            Children.Remove(cell);
        }

        int added = 0;
        for (int i = 0; i < shown; i++)
        {
            var item = _items[i];
            bool known = _cells.TryGetValue(item.Path, out var cell);
            if (!known)
            {
                _cells[item.Path] = cell = new Cell(item);
                Children.Add(cell);
            }
            cell!.Fit(side, known && moving);
            cell.MoveTo(At(i), known && moving);
            if (!known) cell.Enter(Math.Min(added++ * 18, 220));
        }

        _more.Visibility = shown < _items.Count ? Visibility.Visible : Visibility.Collapsed;
        _more.Text = $"+{_items.Count - shown}";
        _more.Width = side;
        var last = At(shown);
        SetLeft(_more, last.X);
        SetTop(_more, last.Y + side / 2 - 11);
    }

    private sealed class Cell : Border
    {
        private readonly TranslateTransform _place = new();
        private readonly ScaleTransform _scale = new();
        private readonly TextBlock _glyph;
        private readonly TextBlock _name;
        private volatile bool _alive = true;

        public Cell(FileItem item)
        {
            Item = item;
            CornerRadius = new CornerRadius(10);
            ToolTip = item.Name; // sulle foto il nome non c'è
            RenderTransformOrigin = new Point(0.5, 0.5);
            RenderTransform = new TransformGroup { Children = { _scale, _place } };
            SetResourceReference(BackgroundProperty, "ContainerHighBrush");

            _glyph = Ui.Icon(FileIcons.Glyph(FileIcons.KindOf(item)), 24);
            _glyph.HorizontalAlignment = HorizontalAlignment.Center;
            _name = Ui.Text(item.Name, 10.5, "SubtleTextBrush");
            _name.TextTrimming = TextTrimming.CharacterEllipsis;
            _name.TextAlignment = TextAlignment.Center;
            _name.Margin = new Thickness(6, 6, 6, 0);
            var inside = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _glyph, _name } };
            Child = inside;

            if (!FileIcons.HasPicture(item)) return;
            if (FileIcons.TryGet(item, PictureSize, out var known)) Use(known, inside);
            else FileIcons.Load(item, PictureSize, picture => { if (_alive) Use(picture, inside); }, () => _alive);
        }

        public FileItem Item { get; }
        public bool IsAlive { set => _alive = value; }

        private void Use(ImageSource? picture, StackPanel inside)
        {
            if (picture == null) return; // resta il simbolo
            if (FileIcons.KindOf(Item) == FileKind.Program)
            {
                inside.Children.Remove(_glyph);
                inside.Children.Insert(0, new Image { Source = picture, Width = 30, Height = 30 });
                return;
            }
            Background = new ImageBrush(picture) { Stretch = Stretch.UniformToFill };
            Child = null;
        }

        public void Fit(double side, bool moving)
        {
            if (Width == side) return;
            double before = Width * _scale.ScaleX / side; // quanto era grande, anche a metà di un altro movimento
            (Width, Height) = (side, side);
            if (moving)
            {
                Motion.To(_scale, ScaleTransform.ScaleXProperty, 1, 260, from: before);
                Motion.To(_scale, ScaleTransform.ScaleYProperty, 1, 260, from: before);
            }
            _glyph.FontSize = side < 80 ? 20 : 28;
        }

        public void MoveTo(Point target, bool moving)
        {
            if (moving)
            {
                Motion.To(_place, TranslateTransform.XProperty, target.X, 260);
                Motion.To(_place, TranslateTransform.YProperty, target.Y, 260);
                return;
            }
            Motion.Set(_place, TranslateTransform.XProperty, target.X);
            Motion.Set(_place, TranslateTransform.YProperty, target.Y);
        }

        public void Enter(double delay)
        {
            Motion.To(_scale, ScaleTransform.ScaleXProperty, 1, 260, Motion.Pop, from: 0.8, delay: delay);
            Motion.To(_scale, ScaleTransform.ScaleYProperty, 1, 260, Motion.Pop, from: 0.8, delay: delay);
            Motion.To(this, OpacityProperty, 1, 150, from: 0, delay: delay);
        }
    }
}
