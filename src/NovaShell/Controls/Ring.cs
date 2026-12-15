using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace NovaShell.Controls;

/// <summary>Indicatore circolare da 0 a 1.</summary>
public sealed class Ring : FrameworkElement
{
    /// <summary>Spessore dell'anello.</summary>
    public double Stroke { get; init; } = 7;

    public static readonly DependencyProperty ValueProperty = Render<double>(nameof(Value), 0);
    public static readonly DependencyProperty FillProperty = Render<Brush?>("Fill", null);
    public static readonly DependencyProperty TrackProperty = Render<Brush?>("Track", null);

    private static DependencyProperty Render<T>(string name, T initial) => DependencyProperty.Register(
        name, typeof(T), typeof(Ring), new FrameworkPropertyMetadata(initial, FrameworkPropertyMetadataOptions.AffectsRender));

    public Ring()
    {
        SetResourceReference(FillProperty, "AccentBrush");
        SetResourceReference(TrackProperty, "ContainerHighBrush");
    }

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public void AnimateTo(double value) => BeginAnimation(ValueProperty,
        new DoubleAnimation(Math.Clamp(value, 0, 1), TimeSpan.FromMilliseconds(450))
        { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });

    protected override void OnRender(DrawingContext dc)
    {
        double radius = (Math.Min(ActualWidth, ActualHeight) - Stroke) / 2;
        if (radius <= 0) return;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        dc.DrawEllipse(null, new Pen((Brush?)GetValue(TrackProperty), Stroke), center, radius, radius);

        double value = Math.Clamp(Value, 0, 0.9999);
        if (value < 0.005) return;

        double angle = value * 2 * Math.PI;
        var arc = new StreamGeometry();
        using (var c = arc.Open())
        {
            c.BeginFigure(new Point(center.X, center.Y - radius), false, false);
            c.ArcTo(new Point(center.X + radius * Math.Sin(angle), center.Y - radius * Math.Cos(angle)),
                new Size(radius, radius), 0, value > 0.5, SweepDirection.Clockwise, true, true);
        }
        arc.Freeze();
        dc.DrawGeometry(null, new Pen((Brush?)GetValue(FillProperty), Stroke)
        { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, arc);
    }
}
