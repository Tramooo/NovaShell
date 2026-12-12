using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ManagedShell.AppBar;

namespace NovaShell.Controls;

/// <summary>
/// Pannello che cresce da un bordo della cornice. La forma è ridisegnata a ogni fotogramma:
/// alla base si raccorda con la cornice (curve concave), in cima ha gli angoli arrotondati.
/// </summary>
public sealed class DrawerPanel : Decorator
{
    public static double Radius => Services.Config.Current.CornerRadius;

    /// <summary>Spazio libero oltre il pannello, per il leggero rimbalzo dell'animazione.</summary>
    public const double Slack = 24;

    /// <summary>0 = chiuso, 1 = aperto. Può superare 1 durante il rimbalzo.</summary>
    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(DrawerPanel),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((DrawerPanel)d).MoveChild()));

    private readonly AppBarEdge _edge;
    private readonly TranslateTransform _offset = new();

    public DrawerPanel(AppBarEdge edge, UIElement child)
    {
        _edge = edge;
        child.RenderTransform = _offset;
        Child = child;
    }

    public double Progress
    {
        get => (double)GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    private bool IsHorizontal => _edge is AppBarEdge.Top or AppBarEdge.Bottom;
    private double FullDepth => Math.Max(0, (IsHorizontal ? ActualHeight : ActualWidth) - Slack);

    protected override Size MeasureOverride(Size constraint)
    {
        Child.Measure(ChildRect(constraint).Size);
        return constraint;
    }

    protected override Size ArrangeOverride(Size size)
    {
        Child.Arrange(ChildRect(size));
        return size;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        MoveChild();
    }

    private Rect ChildRect(Size size)
    {
        double along = Math.Max(0, (IsHorizontal ? size.Width : size.Height) - 2 * Radius);
        double depth = Math.Max(0, (IsHorizontal ? size.Height : size.Width) - Slack);
        return _edge switch
        {
            AppBarEdge.Top => new Rect(Radius, 0, along, depth),
            AppBarEdge.Bottom => new Rect(Radius, Slack, along, depth),
            AppBarEdge.Left => new Rect(0, Radius, depth, along),
            _ => new Rect(Slack, Radius, depth, along),
        };
    }

    private void MoveChild()
    {
        double hidden = (1 - Progress) * FullDepth;
        (_offset.X, _offset.Y) = _edge switch
        {
            AppBarEdge.Top => (0.0, -hidden),
            AppBarEdge.Bottom => (0.0, hidden),
            AppBarEdge.Left => (-hidden, 0.0),
            _ => (hidden, 0.0),
        };
    }

    protected override void OnRender(DrawingContext dc)
    {
        double depth = FullDepth * Progress;
        if (depth < 0.5) return;

        double length = IsHorizontal ? ActualWidth : ActualHeight;
        double r = Math.Min(Radius, depth / 2);

        // Coordinate (lungo il bordo, distanza dal bordo) convertite in quelle dello schermo
        Point At(double along, double away) => _edge switch
        {
            AppBarEdge.Top => new Point(along, away),
            AppBarEdge.Bottom => new Point(along, ActualHeight - away),
            AppBarEdge.Left => new Point(away, along),
            _ => new Point(ActualWidth - away, along),
        };
        bool mirrored = _edge is AppBarEdge.Bottom or AppBarEdge.Left;
        var concave = mirrored ? SweepDirection.Counterclockwise : SweepDirection.Clockwise;
        var convex = mirrored ? SweepDirection.Clockwise : SweepDirection.Counterclockwise;
        var corner = new Size(r, r);

        // I fianchi restano fermi a Radius dal bordo della finestra, anche quando il raggio è ridotto
        double side = Radius;
        var shape = new StreamGeometry();
        using (var c = shape.Open())
        {
            c.BeginFigure(At(side - r, 0), isFilled: true, isClosed: true);
            c.ArcTo(At(side, r), corner, 0, false, concave, false, true);
            c.LineTo(At(side, depth - r), false, true);
            c.ArcTo(At(side + r, depth), corner, 0, false, convex, false, true);
            c.LineTo(At(length - side - r, depth), false, true);
            c.ArcTo(At(length - side, depth - r), corner, 0, false, convex, false, true);
            c.LineTo(At(length - side, r), false, true);
            c.ArcTo(At(length - side + r, 0), corner, 0, false, concave, false, true);
        }
        shape.Freeze();
        dc.DrawGeometry((Brush)FindResource("SurfaceBrush"), null, shape);
    }
}
