using System.Globalization;
using System.Windows;
using System.Windows.Media;
using NovaShell.Services;

namespace NovaShell.Files;

/// <summary>Le colonne dell'elenco. Data, tipo e peso stanno a destra e si spostano insieme quando l'anteprima si apre.</summary>
internal sealed class Columns
{
    public const double Date = 130, Type = 120, Size = 78, Padding = 14;

    public double Width { get; private set; }
    public bool ShowsDate { get; private set; }
    public bool ShowsType { get; private set; }
    /// <summary>In comune a tutte le righe: muoverla non fa ridisegnare niente.</summary>
    public TranslateTransform Shift { get; } = new();

    public void Fit(double width)
    {
        Width = width;
        ShowsDate = width > 430;
        ShowsType = width > 600;
    }

    public double SizeEnd => Width - Padding;
    public double TypeStart => SizeEnd - Size - Type;
    public double DateStart => TypeStart - (ShowsType ? 0 : -Type) - Date;
    public double NameEnd => ShowsDate ? DateStart : SizeEnd - Size;
}

/// <summary>Una riga o una miniatura. Si disegna una volta, poi si sposta soltanto.</summary>
internal sealed class RowView : FrameworkElement
{
    public const double RowHeight = 42, TileWidth = 148, TileHeight = 154;
    private const double TilePicture = 92;

    private readonly Columns _columns;
    private readonly bool _tile;
    private readonly TranslateTransform _place = new();
    private FileItem _item;
    private ImageSource? _picture;
    private bool _selected, _hover, _cut, _drop;
    private volatile bool _alive = true;

    public RowView(FileItem item, Columns columns, bool tile)
    {
        (_item, _columns, _tile) = (item, columns, tile);
        RenderTransform = _place;
        Height = tile ? TileHeight : RowHeight;
        LoadPicture();
    }

    public FileItem Item
    {
        get => _item;
        set
        {
            if (_item == value) return;
            bool changed = _item.Modified != value.Modified || _item.Path != value.Path;
            _item = value;
            if (changed) LoadPicture();
            InvalidateVisual();
        }
    }

    /// <summary>Con una sola voce scelta il colore lo mette l'evidenza che scorre, non la riga.</summary>
    public bool IsSelected { get => _selected; set => Change(ref _selected, value); }
    public bool IsHovered { get => _hover; set => Change(ref _hover, value); }
    public bool IsCut { get => _cut; set => Change(ref _cut, value); }
    public bool IsDropTarget { get => _drop; set => Change(ref _drop, value); }

    private void Change(ref bool field, bool value)
    {
        if (field == value) return;
        field = value;
        InvalidateVisual();
    }

    public Point Target { get; private set; }

    /// <param name="milliseconds">0 = subito lì.</param>
    public void MoveTo(Point target, double milliseconds)
    {
        if (Target == target) return; // già lì, o in viaggio verso lì
        Target = target;
        if (milliseconds <= 0)
        {
            Motion.Set(_place, TranslateTransform.XProperty, target.X);
            Motion.Set(_place, TranslateTransform.YProperty, target.Y);
            return;
        }
        Motion.To(_place, TranslateTransform.XProperty, target.X, milliseconds);
        Motion.To(_place, TranslateTransform.YProperty, target.Y, milliseconds);
    }

    public void EnterFrom(Vector offset, double delay)
    {
        if (offset.X != 0) Motion.To(_place, TranslateTransform.XProperty, Target.X, 320, from: Target.X + offset.X, delay: delay);
        if (offset.Y != 0) Motion.To(_place, TranslateTransform.YProperty, Target.Y, 320, from: Target.Y + offset.Y, delay: delay);
        Motion.To(this, OpacityProperty, 1, 240, from: 0, delay: delay);
    }

    /// <summary>Non serve più: le immagini in attesa si saltano.</summary>
    public void Retire() => _alive = false;

    private int PictureSize => _tile ? 192 : 64;

    private void LoadPicture()
    {
        if (!FileIcons.HasPicture(_item)) return;
        if (FileIcons.TryGet(_item, PictureSize, out var known))
        {
            _picture = known;
            return;
        }
        var asked = _item;
        FileIcons.Load(_item, PictureSize, picture =>
        {
            if (!_alive || picture == null || asked.Path != _item.Path) return;
            _picture = picture;
            InvalidateVisual();
        }, () => _alive);
    }

    protected override Size MeasureOverride(Size available) => new(_tile ? TileWidth : _columns.Width, Height);

    private Brush Colour(string key) => (Brush)FindResource(key);

    private FormattedText Text(string text, double size, string brush, double width, int lines = 1, TextAlignment align = TextAlignment.Left) =>
        new(text, Lang.Culture, FlowDirection.LeftToRight, new Typeface((FontFamily)FindResource("UiFont"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            size, Colour(brush), VisualTreeHelper.GetDpi(this).PixelsPerDip)
        {
            MaxTextWidth = Math.Max(1, width), MaxLineCount = lines, Trimming = TextTrimming.CharacterEllipsis, TextAlignment = align,
        };

    protected override void OnRender(DrawingContext dc)
    {
        double width = _tile ? TileWidth : _columns.Width;
        var bounds = new Rect(0, 0, Math.Max(0, width), Height);
        if (bounds.Width < 40) return;
        dc.DrawRectangle(Brushes.Transparent, null, bounds); // anche il vuoto della riga riceve il mouse
        if (_selected) dc.DrawRoundedRectangle(Colour("ContainerHighBrush"), null, bounds, 14, 14);
        else if (_hover) dc.DrawRoundedRectangle(Colour("HoverBrush"), null, bounds, 14, 14);
        if (_drop) dc.DrawRoundedRectangle(null, new Pen(Colour("AccentBrush"), 2), Rect.Inflate(bounds, -1, -1), 14, 14);

        bool faded = _cut || _item.IsHidden;
        if (faded) dc.PushOpacity(0.5);
        if (_tile) RenderTile(dc);
        else RenderRow(dc);
        if (faded) dc.Pop();
    }

    private void RenderTile(DrawingContext dc)
    {
        DrawPicture(dc, new Rect((TileWidth - TilePicture) / 2 - 14, 12, TilePicture + 28, TilePicture), 44, 12);
        var name = Text(_item.Name, 12.5, "TextBrush", TileWidth - 16, 2, TextAlignment.Center);
        dc.DrawText(name, new Point(8, 12 + TilePicture + 8));
    }

    private void RenderRow(DrawingContext dc)
    {
        DrawPicture(dc, new Rect(Columns.Padding - 2, (RowHeight - 28) / 2, 28, 28), 19, 7);
        double start = Columns.Padding + 40, room = _columns.NameEnd - start - 10;
        var name = Text(_item.Name, 13, "TextBrush", _item.Place.Length > 0 ? room * 0.6 : room);
        dc.DrawText(name, new Point(start, Middle(name)));
        if (_item.Place.Length > 0)
        {
            double at = name.WidthIncludingTrailingWhitespace + 12;
            var place = Text(_item.Place, 11.5, "SubtleTextBrush", room - at);
            if (room - at > 40) dc.DrawText(place, new Point(start + at, Middle(place)));
        }

        dc.PushTransform(_columns.Shift);
        if (_columns.ShowsDate) DrawDetail(dc, DateText(_item.Modified), _columns.DateStart, Columns.Date);
        if (_columns.ShowsType) DrawDetail(dc, FileIcons.TypeName(_item), _columns.TypeStart, Columns.Type);
        if (!_item.IsFolder || _item.IsWeighed) DrawDetail(dc, FileIcons.SizeText(_item.Size), _columns.SizeEnd - Columns.Size, Columns.Size, TextAlignment.Right);
        dc.Pop();
    }

    private void DrawDetail(DrawingContext dc, string text, double x, double width, TextAlignment align = TextAlignment.Left)
    {
        var shown = Text(text, 12, "SubtleTextBrush", width - (align == TextAlignment.Left ? 8 : 0), align: align);
        dc.DrawText(shown, new Point(x, Middle(shown)));
    }

    private static double Middle(FormattedText text) => Math.Round((RowHeight - text.Height) / 2);

    private void DrawPicture(DrawingContext dc, Rect area, double glyphSize, double radius)
    {
        if (_picture == null)
        {
            var glyph = new FormattedText(FileIcons.Glyph(FileIcons.KindOf(_item)), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface((FontFamily)FindResource("IconFont"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), glyphSize, Colour("AccentBrush"),
                VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(glyph, new Point(area.X + (area.Width - glyph.Width) / 2, area.Y + (area.Height - glyph.Height) / 2));
            return;
        }
        bool icon = FileIcons.KindOf(_item) == FileKind.Program;
        double most = icon && _tile ? 48 : double.MaxValue;
        double scale = Math.Min(Math.Min(area.Width, most) / _picture.Width, Math.Min(area.Height, most) / _picture.Height);
        var size = new Size(_picture.Width * scale, _picture.Height * scale);
        var place = new Rect(area.X + (area.Width - size.Width) / 2, area.Y + (area.Height - size.Height) / 2, size.Width, size.Height);
        if (icon)
        {
            dc.DrawImage(_picture, place);
            return;
        }
        if (!_tile)
        {
            // Nelle righe un quadratino pieno, uguale per tutte
            double side = Math.Max(area.Width / _picture.Width, area.Height / _picture.Height);
            place = new Rect(area.X + (area.Width - _picture.Width * side) / 2, area.Y + (area.Height - _picture.Height * side) / 2, _picture.Width * side, _picture.Height * side);
        }
        dc.PushClip(new RectangleGeometry(_tile ? place : area, radius, radius));
        dc.DrawImage(_picture, place);
        dc.Pop();
    }

    private static string DateText(DateTime when)
    {
        if (when.Year < 1981) return ""; // data mancante
        int days = (DateTime.Today - when.Date).Days;
        string time = when.ToString("t", Lang.Culture);
        return days switch
        {
            0 => Lang.T("Oggi", "Today") + ", " + time,
            1 => Lang.T("Ieri", "Yesterday") + ", " + time,
            _ => when.ToString("d MMM yyyy", Lang.Culture),
        };
    }
}
