using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace NovaShell.Services;

public enum ScreenTextState { Found, Empty, NoLanguage, Failed }

/// <param name="Text">Vuoto se non si è trovato niente.</param>
public sealed record ScreenTextResult(ScreenTextState State, string Text = "");

/// <summary>Il testo dentro un'immagine, letto da Windows sul PC: niente va in rete.</summary>
public static partial class ScreenText
{
    private const double Zoom = 2; // il testo dello schermo è piccolo: ingrandito si legge meglio
    private const int Margin = 24; // attaccato al bordo si leggerebbe male

    /// <summary>Un pezzo di riga, come lo vede Windows.</summary>
    private readonly record struct Piece(string Text, Rect Box);

    /// <param name="image">Congelata: si legge da un altro thread.</param>
    public static Task<ScreenTextResult> Read(BitmapSource image)
    {
        bool italian = Lang.IsItalian;
        return Task.Run(async () =>
        {
            try
            {
                if (Engine(italian ? "it" : "en") is not { } engine) return new ScreenTextResult(ScreenTextState.NoLanguage);
                using var bitmap = Prepare(image);
                var result = await engine.RecognizeAsync(bitmap);
                string text = Arrange(result.Lines.Where(l => l.Words.Count > 0).Select(l => new Piece(l.Text, BoxOf(l))), italian);
                return new ScreenTextResult(text == "" ? ScreenTextState.Empty : ScreenTextState.Found, text);
            }
            catch (Exception ex)
            {
                App.Log("Testo dello schermo non letto", ex);
                return new ScreenTextResult(ScreenTextState.Failed);
            }
        });
    }

    /// <summary>Nella lingua di NovaShell; se Windows non la sa leggere, in una di quelle dell'utente o in una qualsiasi.</summary>
    private static OcrEngine? Engine(string language)
    {
        var known = OcrEngine.AvailableRecognizerLanguages;
        if (known.FirstOrDefault(l => l.LanguageTag.Split('-')[0].Equals(language, StringComparison.OrdinalIgnoreCase)) is { } ours
            && OcrEngine.TryCreateFromLanguage(ours) is { } engine) return engine;
        return OcrEngine.TryCreateFromUserProfileLanguages() ?? (known.Count > 0 ? OcrEngine.TryCreateFromLanguage(known[0]) : null);
    }

    /// <summary>Ingrandita quanto Windows permette, con un margine del colore dell'angolo.</summary>
    private static SoftwareBitmap Prepare(BitmapSource image)
    {
        double most = (double)(OcrEngine.MaxImageDimension - 2 * Margin - 1) / Math.Max(image.PixelWidth, image.PixelHeight);
        double scale = Math.Min(Zoom, most);
        var source = new TransformedBitmap(new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0), new ScaleTransform(scale, scale));
        int width = source.PixelWidth + 2 * Margin, height = source.PixelHeight + 2 * Margin;
        var corner = new int[1];
        source.CopyPixels(new Int32Rect(0, 0, 1, 1), corner, 4, 0);
        var pixels = new byte[width * height * 4];
        MemoryMarshal.Cast<byte, int>(pixels.AsSpan()).Fill(corner[0]);
        source.CopyPixels(new Int32Rect(0, 0, source.PixelWidth, source.PixelHeight), pixels, width * 4, (Margin * width + Margin) * 4);
        return SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Ignore);
    }

    private static Rect BoxOf(OcrLine line)
    {
        var box = Rect.Empty;
        foreach (var word in line.Words)
        {
            var r = word.BoundingRect;
            box.Union(new Rect(r.X, r.Y, r.Width, r.Height));
        }
        return box;
    }

    /// <summary>Rimette i pezzi alla stessa altezza su una riga, e una riga vuota dove sullo schermo c'è uno stacco.</summary>
    private static string Arrange(IEnumerable<Piece> pieces, bool italian)
    {
        var rows = new List<(Rect box, List<Piece> pieces)>();
        foreach (var piece in pieces.OrderBy(p => p.Box.Top + p.Box.Height / 2))
        {
            if (rows.Count > 0 && SameRow(rows[^1].box, piece.Box)) rows[^1].pieces.Add(piece);
            else rows.Add((piece.Box, [piece]));
        }
        if (rows.Count == 0) return "";

        var boxes = rows.Select(r => r.pieces.Aggregate(Rect.Empty, (all, p) => Rect.Union(all, p.Box))).ToList();
        var gaps = boxes.Zip(boxes.Skip(1), (above, below) => Math.Max(0, below.Top - above.Bottom)).ToList();
        double apart = Math.Max(1.2 * Middle(boxes.Select(b => b.Height)), 1.6 * Middle(gaps));

        var text = new StringBuilder();
        for (int i = 0; i < rows.Count; i++)
        {
            if (i > 0) text.Append(gaps[i - 1] > apart ? Environment.NewLine + Environment.NewLine : Environment.NewLine);
            text.AppendJoin(' ', rows[i].pieces.OrderBy(p => p.Box.Left).Select(p => p.Text));
        }
        // In italiano Windows scambia spesso l'apostrofo inglese per un pallino: «isn•t»
        string found = Dot().Replace(text.ToString(), "'").Trim();
        return italian ? Article().Replace(found, "Il") : found;
    }

    private static bool SameRow(Rect row, Rect piece)
    {
        double shared = Math.Min(row.Bottom, piece.Bottom) - Math.Max(row.Top, piece.Top);
        return shared > 0.5 * Math.Min(row.Height, piece.Height);
    }

    private static double Middle(IEnumerable<double> values)
    {
        var sorted = values.Order().ToList();
        return sorted.Count == 0 ? 0 : sorted[(sorted.Count - 1) / 2];
    }

    [GeneratedRegex(@"(?<=\p{L})•(?=\p{L})")]
    private static partial Regex Dot();

    /// <summary>«Il» a inizio frase letto come due i maiuscole, che nel carattere di Windows sono quasi uguali. I numeri romani restano.</summary>
    [GeneratedRegex(@"(?<=^|[.!?:«""(] ?)II(?= (?!(?:guerra|secolo|millennio|parte|grado|edizione|capitolo|livello|semestre|trimestre|classe|serie)\b)\p{Ll})", RegexOptions.Multiline)]
    private static partial Regex Article();
}
