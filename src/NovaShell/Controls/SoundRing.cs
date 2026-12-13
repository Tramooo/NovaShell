using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace NovaShell.Controls;

/// <summary>Barre a raggiera che seguono la musica: i bassi in basso, gli acuti in alto, uguali dai due lati.</summary>
public sealed class SoundRing : FrameworkElement
{
    private const double Stroke = 3.4, Rest = 1; // da ferme restano puntini

    private static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        "Fill", typeof(Brush), typeof(SoundRing), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private readonly Stopwatch _clock = new();
    private double[] _levels = [], _target = [];
    private Action<double[]>? _read;

    public SoundRing()
    {
        IsHitTestVisible = false;
        SetResourceReference(FillProperty, "AccentBrush");
    }

    /// <summary>Raggio da cui partono le barre.</summary>
    public double Inner { get; set; }

    /// <summary>Comincia a muoversi, chiedendo i livelli a ogni fotogramma.</summary>
    public void Start(int bands, Action<double[]> read)
    {
        if (_read != null) return;
        if (_levels.Length != bands) (_levels, _target) = (new double[bands], new double[bands]);
        _read = read;
        _clock.Restart();
        CompositionTarget.Rendering += OnFrame;
    }

    /// <summary>Le barre tornano puntini.</summary>
    public void Stop()
    {
        if (_read == null) return;
        _read = null;
        CompositionTarget.Rendering -= OnFrame;
        Array.Clear(_levels);
        InvalidateVisual();
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        double time = Math.Min(_clock.Elapsed.TotalMilliseconds, 100);
        if (time < 8) return; // sugli schermi veloci basta meno
        _clock.Restart();
        _read!(_target);

        // Salgono subito e scendono con calma
        double up = 1 - Math.Exp(-time / 25), down = 1 - Math.Exp(-time / 140);
        double moved = 0;
        for (int i = 0; i < _levels.Length; i++)
        {
            double step = (_target[i] - _levels[i]) * (_target[i] > _levels[i] ? up : down);
            _levels[i] += step;
            moved = Math.Max(moved, Math.Abs(step));
        }
        if (moved > 0.0005) InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double longest = Math.Min(ActualWidth, ActualHeight) / 2 - Inner - Stroke / 2;
        if (longest <= 0 || _levels.Length == 0 || GetValue(FillProperty) is not Brush fill) return;

        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        var bars = new StreamGeometry();
        using (var c = bars.Open())
        {
            int count = _levels.Length * 2;
            for (int i = 0; i < count; i++)
            {
                double level = _levels[i < _levels.Length ? i : count - 1 - i];
                double angle = Math.PI / 2 + (i + 0.5) / count * 2 * Math.PI;
                var direction = new Vector(Math.Cos(angle), Math.Sin(angle));
                c.BeginFigure(center + direction * Inner, false, false);
                c.LineTo(center + direction * (Inner + Rest + level * (longest - Rest)), true, false);
            }
        }
        bars.Freeze();
        dc.DrawGeometry(null, new Pen(fill, Stroke) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, bars);
    }
}
