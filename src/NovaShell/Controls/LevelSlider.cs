using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace NovaShell.Controls;

/// <summary>Cursore verticale a pillola, da 0 a 1. Si trascina o si usa la rotellina.</summary>
public sealed class LevelSlider : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = Render<double>(nameof(Value), 0);
    public static readonly DependencyProperty FillProperty = Render<Brush?>("Fill", null);
    public static readonly DependencyProperty TrackProperty = Render<Brush?>("Track", null);

    private static DependencyProperty Render<T>(string name, T initial) => DependencyProperty.Register(
        name, typeof(T), typeof(LevelSlider), new FrameworkPropertyMetadata(initial, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Solo quando il valore è cambiato dall'utente.</summary>
    public event Action<double>? Changed;

    public LevelSlider()
    {
        Cursor = Cursors.Hand;
        SetResourceReference(FillProperty, "AccentBrush");
        SetResourceReference(TrackProperty, "ContainerHighBrush");
    }

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, Math.Clamp(value, 0, 1));
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        double radius = w / 2;
        var bounds = new Rect(0, 0, w, h);
        dc.PushClip(new RectangleGeometry(bounds, radius, radius));
        dc.DrawRectangle((Brush?)GetValue(TrackProperty), null, bounds);

        double filled = h * Value;
        if (filled > 0.5)
        {
            // Prosegue sotto il bordo: gli angoli in basso li taglia la pillola
            double r = Math.Min(14, filled / 2);
            dc.DrawRoundedRectangle((Brush?)GetValue(FillProperty), null, new Rect(0, h - filled, w, filled + r), r, r);
        }
        dc.Pop();
    }

    private void SetByUser(double value)
    {
        Value = value;
        Changed?.Invoke(Value);
    }

    private void SetFromMouse(MouseEventArgs e) => SetByUser(1 - e.GetPosition(this).Y / ActualHeight);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        CaptureMouse();
        SetFromMouse(e);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (IsMouseCaptured) SetFromMouse(e);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        SetByUser(Value + Math.Sign(e.Delta) * 0.02);
        e.Handled = true;
    }
}
