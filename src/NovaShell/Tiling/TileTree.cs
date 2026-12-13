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

    public void Insert(ManagedWindow window, ManagedWindow? beside)
    {
        var leaf = new TileNode { Window = window };
        if (_root == null)
        {
            _root = leaf;
            return;
        }

        var target = Find(beside) ?? VisibleLeaves.LastOrDefault() ?? Leaves.Last();
        var split = new TileNode { SideBySide = target.Bounds.Width >= target.Bounds.Height, Bounds = target.Bounds };
        Replace(target, split);
        (split.First, split.Second) = (target, leaf);
        target.Parent = leaf.Parent = split;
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
            if (node.SideBySide)
            {
                first.Right = area.Left + (int)((area.Width - gap) * node.Ratio);
                second.Left = first.Right + gap;
            }
            else
            {
                first.Bottom = area.Top + (int)((area.Height - gap) * node.Ratio);
                second.Top = first.Bottom + gap;
            }
            Layout(node.First, first, gap);
            Layout(node.Second, second, gap);
        }
    }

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
            SetRatio(node, node.Ratio + delta);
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
