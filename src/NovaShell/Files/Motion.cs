using System.Windows;
using System.Windows.Media.Animation;
using NovaShell.Services;

namespace NovaShell.Files;

/// <summary>I movimenti dell'esplora file, con i tempi scelti nelle impostazioni. A zero è tutto immediato.</summary>
internal static class Motion
{
    /// <summary>Scivola e si ferma.</summary>
    public static readonly IEasingFunction Glide = Frozen(new CubicEase { EasingMode = EasingMode.EaseOut });
    /// <summary>Parte piano, per ciò che se ne va.</summary>
    public static readonly IEasingFunction Leave = Frozen(new CubicEase { EasingMode = EasingMode.EaseIn });
    /// <summary>Supera di poco e torna: lo stesso rimbalzo dei pannelli di NovaShell.</summary>
    public static readonly IEasingFunction Pop = Frozen(new BackEase { Amplitude = 0.22, EasingMode = EasingMode.EaseOut });

    private static EasingFunctionBase Frozen(EasingFunctionBase easing)
    {
        easing.Freeze();
        return easing;
    }

    public static double Scale => Config.Current.AnimationScale;

    /// <param name="from">Da dove parte; null da dove si trova adesso, anche a metà di un altro movimento.</param>
    /// <param name="delay">Millisecondi di attesa, in cui resta in <paramref name="from"/>.</param>
    public static void To(IAnimatable target, DependencyProperty property, double to, double milliseconds, IEasingFunction? easing = null,
        double? from = null, double delay = 0, Action? done = null)
    {
        if (Scale <= 0)
        {
            target.BeginAnimation(property, null);
            ((DependencyObject)target).SetValue(property, to);
            done?.Invoke();
            return;
        }
        var length = TimeSpan.FromMilliseconds(milliseconds * Scale);
        var easingUsed = easing ?? Glide;
        AnimationTimeline animation;
        if (delay > 0 && from is { } start)
        {
            // Con un BeginTime l'attesa mostrerebbe già il valore finale
            var wait = TimeSpan.FromMilliseconds(delay * Scale);
            animation = new DoubleAnimationUsingKeyFrames
            {
                KeyFrames =
                {
                    new DiscreteDoubleKeyFrame(start, TimeSpan.Zero), new DiscreteDoubleKeyFrame(start, wait),
                    new EasingDoubleKeyFrame(to, wait + length, easingUsed),
                },
            };
        }
        else animation = new DoubleAnimation(to, length) { From = from, EasingFunction = easingUsed };
        if (done != null) animation.Completed += (_, _) => done();
        target.BeginAnimation(property, animation);
    }

    /// <summary>Subito lì, fermando ogni movimento.</summary>
    public static void Set(IAnimatable target, DependencyProperty property, double value)
    {
        target.BeginAnimation(property, null);
        ((DependencyObject)target).SetValue(property, value);
    }
}
