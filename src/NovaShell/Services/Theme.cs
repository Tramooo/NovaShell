using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NovaShell.Services;

/// <summary>
/// Ricava la palette di tutta la shell dallo sfondo: trova la tinta dominante e
/// ne genera le varianti nello spazio colore OKLCH, dove la luminosità percepita è uniforme.
/// Così il testo resta leggibile con qualunque sfondo.
/// </summary>
public static class Theme
{
    private const double DefaultHue = 290; // viola, se lo sfondo è in bianco e nero

    /// <summary>Se vero, anche le app di Windows prendono questi colori.</summary>
    public static bool SyncWindows { get; set; }

    public static Color Accent { get; private set; }

    public static event Action? Changed;

    public static void ApplyFrom(string? wallpaperPath)
    {
        var (hue, strength) = ColorOf(wallpaperPath);
        ApplyToShell(hue, strength);
        if (SyncWindows)
        {
            double[] lightness = [0.91, 0.83, 0.74, 0.60, 0.50, 0.40, 0.30];
            WindowsColors.Apply(lightness.Select(l => FromOklch(l, 0.105 * strength, hue, 255)).ToArray());
        }
    }

    /// <summary>Prova i colori di un'immagine solo su NovaShell, senza toccare quelli di Windows.</summary>
    public static void Try(BitmapSource image)
    {
        if (!Config.Current.AutoColor) return;
        var (hue, strength) = DominantHue(image);
        ApplyToShell(hue, strength);
    }

    /// <summary>Toglie la prova.</summary>
    public static void EndTry(string? wallpaperPath)
    {
        var (hue, strength) = ColorOf(wallpaperPath);
        ApplyToShell(hue, strength);
    }

    private static (double hue, double strength) ColorOf(string? wallpaperPath)
    {
        if (!Config.Current.AutoColor) return (Config.Current.Hue, 1);
        if (wallpaperPath != null)
        {
            try
            {
                return DominantHue(ImageLoader.Load(wallpaperPath, 96));
            }
            catch (Exception ex)
            {
                App.Log("Colori non ricavati dallo sfondo", ex);
            }
        }
        return (DefaultHue, 0.6);
    }

    private static void ApplyToShell(double hue, double strength)
    {
        // Nome risorsa, luminosità, saturazione
        Set("SurfaceBrush", 0.18, 0.018, hue, strength);       // cornice e barra
        Set("ContainerBrush", 0.235, 0.024, hue, strength);    // gruppi dentro la barra, pannelli
        Set("ContainerHighBrush", 0.30, 0.032, hue, strength); // elemento selezionato
        Set("AccentBrush", 0.83, 0.095, hue, strength);
        Set("OnAccentBrush", 0.26, 0.06, hue, strength);       // testo sopra l'accento
        Set("AlertBrush", 0.80, 0.12, 60, 1);                  // finestra che chiede attenzione
        Set("TextBrush", 0.93, 0.012, hue, strength);
        Set("SubtleTextBrush", 0.74, 0.022, hue, strength);
        Set("OutlineBrush", 0.36, 0.028, hue, strength);
        Set("HoverBrush", 0.90, 0.03, hue, strength, alpha: 28);

        Accent = ((SolidColorBrush)Application.Current.Resources["AccentBrush"]).Color;
        Changed?.Invoke();
    }

    /// <summary>Colore di una tinta, per il selettore nelle impostazioni.</summary>
    public static Color Preview(double hue) => FromOklch(0.75, 0.13, hue, 255);

    private static void Set(string key, double l, double c, double hue, double strength, byte alpha = 255)
    {
        var brush = new SolidColorBrush(FromOklch(l, c * strength, hue, alpha));
        brush.Freeze();
        Application.Current.Resources[key] = brush;
    }

    /// <summary>Tinta dominante (gradi) e quanto è colorata l'immagine (0 = grigia, 1 = vivace).</summary>
    private static (double hue, double strength) DominantHue(BitmapSource source)
    {
        var image = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int stride = image.PixelWidth * 4;
        var pixels = new byte[stride * image.PixelHeight];
        image.CopyPixels(pixels, stride, 0);

        const int bins = 36;
        var weight = new double[bins];
        var sumA = new double[bins];
        var sumB = new double[bins];

        for (int i = 0; i < pixels.Length; i += 4)
        {
            var (l, a, b) = ToOklab(pixels[i + 2], pixels[i + 1], pixels[i]);
            double chroma = Math.Sqrt(a * a + b * b);
            if (chroma < 0.02 || l < 0.15 || l > 0.97) continue;

            double h = (Math.Atan2(b, a) * 180 / Math.PI + 360) % 360;
            int bin = Math.Min(bins - 1, (int)(h / 360 * bins));
            weight[bin] += chroma;
            sumA[bin] += a;
            sumB[bin] += b;
        }

        // Somma i settori vicini, così una tinta a cavallo di due non viene penalizzata
        int best = 0;
        double bestScore = 0;
        for (int i = 0; i < bins; i++)
        {
            double score = weight[i] + 0.6 * (weight[(i + 1) % bins] + weight[(i + bins - 1) % bins]);
            if (score > bestScore) (best, bestScore) = (i, score);
        }

        double meanChroma = bestScore / (pixels.Length / 4.0);
        if (meanChroma < 0.002) return (DefaultHue, 0.15);

        double hue = (Math.Atan2(sumB[best], sumA[best]) * 180 / Math.PI + 360) % 360;
        return (hue, Math.Clamp(0.5 + meanChroma * 15, 0.5, 1.0));
    }

    private static (double l, double a, double b) ToOklab(byte r8, byte g8, byte b8)
    {
        double r = ToLinear(r8), g = ToLinear(g8), b = ToLinear(b8);
        double l = Math.Cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
        double m = Math.Cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
        double s = Math.Cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
        return (0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s,
                1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s,
                0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s);
    }

    private static Color FromOklch(double lightness, double chroma, double hue, byte alpha)
    {
        double rad = hue * Math.PI / 180;

        // Se il colore non è rappresentabile sullo schermo, riduce la saturazione
        while (true)
        {
            double a = chroma * Math.Cos(rad), b = chroma * Math.Sin(rad);
            double l = Math.Pow(lightness + 0.3963377774 * a + 0.2158037573 * b, 3);
            double m = Math.Pow(lightness - 0.1055613458 * a - 0.0638541728 * b, 3);
            double s = Math.Pow(lightness - 0.0894841775 * a - 1.2914855480 * b, 3);
            double r = 4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s;
            double g = -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s;
            double bl = -0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s;

            if (chroma <= 0.001 || (InRange(r) && InRange(g) && InRange(bl)))
                return Color.FromArgb(alpha, ToSrgb(r), ToSrgb(g), ToSrgb(bl));
            chroma *= 0.92;
        }
    }

    private static bool InRange(double v) => v is >= -0.0005 and <= 1.0005;

    private static double ToLinear(byte v)
    {
        double c = v / 255.0;
        return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    }

    private static byte ToSrgb(double v)
    {
        v = Math.Clamp(v, 0, 1);
        double c = v <= 0.0031308 ? v * 12.92 : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055;
        return (byte)Math.Round(c * 255);
    }
}
