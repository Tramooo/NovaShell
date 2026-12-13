using NovaShell.Services;

namespace NovaShell.Tiling;

public enum Direction { Left, Up, Right, Down }

/// <summary>Un riquadro con una finestra, oppure una divisione in due parti.</summary>
public sealed class TileNode
{
    public TileNode? Parent, First, Second;
    public ManagedWindow? Window;
    public bool SideBySide;
    public double Ratio = 0.5;
    public WindowTools.PixelRect Bounds;

    public bool HasVisible => Window != null ? !Window.IsMinimized : First!.HasVisible || Second!.HasVisible;
}

/// <summary>
/// Disposizione "dwindle" di Hyprland: ogni nuova finestra divide in due quella attiva, lungo il lato maggiore.
/// Le finestre minimizzate tengono il loro posto ma non occupano spazio.
/// </summary>
public sealed class TileTree
{
    private TileNode? _root;

    public IEnumerable<TileNode> Leaves => Walk(_root).Where(n => n.Window != null);

    /// <summary>Solo i riquadri che si vedono.</summary>
    public IEnumerable<TileNode> VisibleLeaves => Leaves.Where(n => n.HasVisible);

    private static IEnumerable<TileNode> Walk(TileNode? node)
    {
        if (node == null) return [];
        return node.Window != null ? [node] : Walk(node.First).Concat(Walk(node.Second));
    }

    public TileNode? Find(ManagedWindow? window) => window == null ? null : Leaves.FirstOrDefault(n => n.Window == window);

    /// <summary>
    /// Divide in due la finestra attiva, lungo il lato maggiore: aprendone tante di seguito si forma una spirale.
    /// Se così le altre si stringerebbero troppo, si prova nell'altro verso e poi con la più grande.
    /// </summary>
    public void Insert(ManagedWindow window, ManagedWindow? beside, WindowTools.PixelRect area, int gap)
    {
        var leaf = new TileNode { Window = window };
        if (_root == null)
        {
            _root = leaf;
            return;
        }

        var target = Find(beside) is { HasVisible: true } active ? active : VisibleLeaves.LastOrDefault() ?? Leaves.Last();
        bool sideBySide = target.Bounds.Width >= target.Bounds.Height;
        if (window.IsMinimized || !target.HasVisible)
        {
            Split(target, leaf, sideBySide);
            return;
        }

        // Con due metà troppo piccole conta la forma: si alterna il verso e le altre si stringono, così la spirale continua
        var (old, size) = (target.Window!, target.Bounds);
        bool halves = sideBySide ? old.MinWidth + gap + window.MinWidth <= size.Width : old.MinHeight + gap + window.MinHeight <= size.Height;
        if (!halves && target.Parent is { } parent) sideBySide = !parent.SideBySide;

        var candidates = VisibleLeaves.Where(n => n != target)
            .OrderByDescending(n => (long)n.Bounds.Width * n.Bounds.Height)
            .SelectMany(n =>
            {
                bool wide = n.Bounds.Width >= n.Bounds.Height;
                return new[] { (node: n, sideBySide: wide), (node: n, sideBySide: !wide) };
            })
            .Prepend((node: target, sideBySide: !sideBySide)).Prepend((node: target, sideBySide)).ToList();

        foreach (bool gently in new[] { true, false })
        {
            foreach (var (node, side) in candidates)
            {
                Split(node, leaf, side);
                if (Fits(area, gap) && (!gently || KeepsShape(area, gap))) return;
                Remove(window);
            }
        }
        Split(target, leaf, sideBySide); // non c'è posto per tutte
    }

    private void Split(TileNode target, TileNode leaf, bool sideBySide)
    {
        var split = new TileNode { SideBySide = sideBySide, Bounds = target.Bounds };
        Replace(target, split);
        (split.First, split.Second) = (target, leaf);
        target.Parent = leaf.Parent = split;
    }

    /// <summary>Lo spazio minimo che serve a un riquadro e a quelli che contiene.</summary>
    private static (int width, int height) MinOf(TileNode node, int gap)
    {
        if (!node.HasVisible) return (0, 0);
        if (node.Window is { } window) return (window.MinWidth, window.MinHeight);
        var (a, b) = (MinOf(node.First!, gap), MinOf(node.Second!, gap));
        int space = IsSplitVisible(node) ? gap : 0;
        return node.SideBySide
            ? (a.width + space + b.width, Math.Max(a.height, b.height))
            : (Math.Max(a.width, b.width), a.height + space + b.height);
    }

    private bool Fits(WindowTools.PixelRect area, int gap)
    {
        if (_root == null) return true;
        var (width, height) = MinOf(_root, gap);
        return width <= area.Width && height <= area.Height;
    }

    /// <summary>Vero se le dimensioni minime non costringono nessuna parte molto sotto la misura che le spetta.</summary>
    private bool KeepsShape(WindowTools.PixelRect area, int gap)
    {
        const double least = 0.6;
        bool Check(TileNode node)
        {
            if (node.Window != null || !node.HasVisible) return true;
            if (IsSplitVisible(node))
            {
                int Side(TileNode n) => node.SideBySide ? n.Bounds.Width : n.Bounds.Height;
                int size = Side(node) - gap;
                if (Side(node.First!) < (int)(size * node.Ratio * least) || Side(node.Second!) < (int)(size * (1 - node.Ratio) * least)) return false;
            }
            return Check(node.First!) && Check(node.Second!);
        }
        Layout(area, gap);
        return _root == null || Check(_root);
    }

    /// <summary>
    /// Se con questa disposizione qualcuna non ci sta, la rifà da capo. Succede quando una finestra torna da icona,
    /// cambia schermo o rivela una dimensione minima. Se non c'è posto per tutte resta com'è, finché non se ne chiude una.
    /// </summary>
    public void Repack(WindowTools.PixelRect area, int gap)
    {
        if (Fits(area, gap)) return;
        var windows = Leaves.Select(n => n.Window!).OrderBy(w => w.IsMinimized).ToList();
        // Nell'ordine di adesso; se non basta, prima le più ingombranti
        foreach (var order in new[] { windows, windows.OrderBy(w => w.IsMinimized).ThenByDescending(w => (long)w.MinWidth * w.MinHeight).ToList() })
        {
            var other = new TileTree();
            ManagedWindow? last = null;
            foreach (var window in order)
            {
                other.Insert(window, last, area, gap);
                other.Layout(area, gap);
                if (!window.IsMinimized) last = window;
            }
            if (!other.Fits(area, gap)) continue;
            _root = other._root;
            return;
        }
    }

    public void Remove(ManagedWindow window)
    {
        if (Find(window) is not { } leaf) return;
        if (leaf.Parent is not { } parent)
        {
            _root = null;
            return;
        }
        Replace(parent, parent.First == leaf ? parent.Second! : parent.First!);
    }

    private void Replace(TileNode old, TileNode with)
    {
        with.Parent = old.Parent;
        if (old.Parent == null) _root = with;
        else if (old.Parent.First == old) old.Parent.First = with;
        else old.Parent.Second = with;
    }

    public void Layout(WindowTools.PixelRect area, int gap)
    {
        if (_root is { HasVisible: true }) Layout(_root, area, gap);
    }

    private static void Layout(TileNode node, WindowTools.PixelRect area, int gap)
    {
        node.Bounds = area;
        if (node.Window != null) return;

        if (!node.First!.HasVisible) Layout(node.Second!, area, gap);
        else if (!node.Second!.HasVisible) Layout(node.First, area, gap);
        else
        {
            var (first, second) = (area, area);
            var (a, b) = (MinOf(node.First, gap), MinOf(node.Second, gap));
            if (node.SideBySide)
            {
                first.Right = area.Left + Share(area.Width - gap, node.Ratio, a.width, b.width);
                second.Left = first.Right + gap;
            }
            else
            {
                first.Bottom = area.Top + Share(area.Height - gap, node.Ratio, a.height, b.height);
                second.Top = first.Bottom + gap;
            }
            Layout(node.First, first, gap);
            Layout(node.Second, second, gap);
        }
    }

    /// <summary>La parte della prima metà: quella scelta, purché nessuna delle due scenda sotto il suo minimo.</summary>
    private static int Share(int size, double ratio, int first, int second) =>
        first + second > size ? (int)((long)size * first / (first + second)) : Math.Clamp((int)(size * ratio), first, size - second);

    /// <summary>Quanto b è oltre a in una direzione; negativo se non lo è.</summary>
    public static int Distance(WindowTools.PixelRect a, WindowTools.PixelRect b, Direction direction) => direction switch
    {
        Direction.Left => a.Left - b.Right,
        Direction.Right => b.Left - a.Right,
        Direction.Up => a.Top - b.Bottom,
        _ => b.Top - a.Bottom,
    };

    /// <summary>Quanto bordo hanno in comune lungo quella direzione.</summary>
    public static int Overlap(WindowTools.PixelRect a, WindowTools.PixelRect b, Direction direction) =>
        direction is Direction.Left or Direction.Right
            ? Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top)
            : Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);

    public TileNode? Neighbor(TileNode from, Direction direction)
    {
        var a = from.Bounds;
        return VisibleLeaves.Where(n => n != from).Select(n =>
        {
            return (node: n, distance: Distance(a, n.Bounds, direction), overlap: Overlap(a, n.Bounds, direction));
        })
        .Where(x => x.distance >= 0 && x.overlap > 0)
        .OrderBy(x => x.distance).ThenByDescending(x => x.overlap)
        .Select(x => x.node).FirstOrDefault();
    }

    /// <summary>Sposta la divisione più vicina nella direzione indicata.</summary>
    public void Resize(TileNode leaf, Direction direction, double amount)
    {
        bool sideBySide = direction is Direction.Left or Direction.Right;
        double delta = direction is Direction.Right or Direction.Down ? amount : -amount;
        for (var node = leaf.Parent; node != null; node = node.Parent)
        {
            if (node.SideBySide != sideBySide || !IsSplitVisible(node)) continue;
            // Dalla divisione che si vede: una dimensione minima può averla spostata da quella scelta
            var (all, first) = (node.Bounds, node.First!.Bounds);
            double now = sideBySide ? (double)first.Width / all.Width : (double)first.Height / all.Height;
            SetRatio(node, now + delta);
            return;
        }
    }

    /// <summary>Adegua le divisioni dopo che un bordo della finestra è stato trascinato con il mouse.</summary>
    public void ResizeTo(TileNode leaf, WindowTools.PixelRect old, WindowTools.PixelRect rect, int gap)
    {
        const int tolerance = 4;
        if (Math.Abs(rect.Right - old.Right) > tolerance) MoveSplit(leaf, true, true, rect.Right, gap);
        if (Math.Abs(rect.Left - old.Left) > tolerance) MoveSplit(leaf, true, false, rect.Left - gap, gap);
        if (Math.Abs(rect.Bottom - old.Bottom) > tolerance) MoveSplit(leaf, false, true, rect.Bottom, gap);
        if (Math.Abs(rect.Top - old.Top) > tolerance) MoveSplit(leaf, false, false, rect.Top - gap, gap);
    }

    private static void MoveSplit(TileNode leaf, bool sideBySide, bool leafIsFirst, int position, int gap)
    {
        for (TileNode child = leaf, node = leaf.Parent!; node != null; (child, node) = (node, node.Parent!))
        {
            if (node.SideBySide != sideBySide || node.First == child != leafIsFirst || !IsSplitVisible(node)) continue;
            int start = sideBySide ? node.Bounds.Left : node.Bounds.Top;
            int size = (sideBySide ? node.Bounds.Width : node.Bounds.Height) - gap;
            if (size > 0) SetRatio(node, (position - start) / (double)size);
            return;
        }
    }

    private static bool IsSplitVisible(TileNode node) => node.First!.HasVisible && node.Second!.HasVisible;
    private static void SetRatio(TileNode node, double ratio) => node.Ratio = Math.Clamp(ratio, 0.15, 0.85);
}
