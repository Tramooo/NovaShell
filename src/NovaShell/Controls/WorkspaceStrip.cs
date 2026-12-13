using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NovaShell.Tiling;

namespace NovaShell.Controls;

/// <summary>
/// I workspace nella barra: numero se attivo o con finestre, puntino se vuoto.
/// L'evidenziazione scivola da uno all'altro. Clic o rotellina per cambiare.
/// </summary>
public sealed class WorkspaceStrip : FrameworkElement
{
    private const double Cell = 28, Pad = 4;
    private const int AlwaysShown = 5;

    private static readonly DependencyProperty PositionProperty = Render<double>("Position", 0);
    private static readonly DependencyProperty BackProperty = Render<Brush?>("Back", null);
    private static readonly DependencyProperty ActiveProperty = Render<Brush?>("Active", null);
    private static readonly DependencyProperty OnActiveProperty = Render<Brush?>("OnActive", null);
    private static readonly DependencyProperty TextProperty = Render<Brush?>("Text", null);
    private static readonly DependencyProperty EmptyProperty = Render<Brush?>("Empty", null);

    private static DependencyProperty Render<T>(string name, T initial) => DependencyProperty.Register(
        name, typeof(T), typeof(WorkspaceStrip), new FrameworkPropertyMetadata(initial, FrameworkPropertyMetadataOptions.AffectsRender));

    private ScreenSpace? _screen;
    private int _count = AlwaysShown;

    public WorkspaceStrip()
    {
        Cursor = Cursors.Hand;
        SetResourceReference(BackProperty, "ContainerBrush");
        SetResourceReference(ActiveProperty, "AccentBrush");
        SetResourceReference(OnActiveProperty, "OnAccentBrush");
        SetResourceReference(TextProperty, "TextBrush");
        SetResourceReference(EmptyProperty, "SubtleTextBrush");
    }

    public void Attach(WindowManager manager, ScreenSpace screen)
    {
        _screen = screen;
        manager.Changed += Update;
        Unloaded += (_, _) => manager.Changed -= Update; // la barra si ricrea quando cambia la cornice
        Update();
    }

    private void Update()
    {
        _count = AlwaysShown;
        for (int i = AlwaysShown; i < WindowManager.WorkspaceCount; i++)
            if (i == _screen!.Current || _screen.IsOccupied(i)) _count = i + 1;

        InvalidateMeasure();
        InvalidateVisual();
        BeginAnimation(PositionProperty, new DoubleAnimation(_screen!.Current, TimeSpan.FromMilliseconds(260))
        { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    protected override Size MeasureOverride(Size available) => new(36, _count * Cell + 2 * Pad);

    protected override void OnRender(DrawingContext dc)
    {
        if (_screen == null) return;
        Brush? Get(DependencyProperty p) => (Brush?)GetValue(p);
        double center = ActualWidth / 2;
        dc.DrawRoundedRectangle(Get(BackProperty), null, new Rect(0, 0, ActualWidth, ActualHeight), 14, 14);

        double y = Pad + (double)GetValue(PositionProperty) * Cell;
        dc.DrawRoundedRectangle(Get(ActiveProperty), null, new Rect(Pad, y, ActualWidth - 2 * Pad, Cell), 11, 11);

        var font = new Typeface((FontFamily)FindResource("UiFont"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        for (int i = 0; i < _count; i++)
        {
            double middle = Pad + (i + 0.5) * Cell;
            bool active = i == _screen.Current;
            if (!active && !_screen.IsOccupied(i))
            {
                dc.DrawEllipse(Get(EmptyProperty), null, new Point(center, middle), 2.5, 2.5);
                continue;
            }
            var text = new FormattedText((i + 1).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, font, 13, Get(active ? OnActiveProperty : TextProperty), dpi);
            dc.DrawText(text, new Point(center - text.Width / 2, middle - text.Height / 2));
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) =>
        _screen?.SwitchTo(Math.Clamp((int)((e.GetPosition(this).Y - Pad) / Cell), 0, _count - 1));

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        _screen?.SwitchTo(_screen.Current - Math.Sign(e.Delta));
        e.Handled = true;
    }
}
