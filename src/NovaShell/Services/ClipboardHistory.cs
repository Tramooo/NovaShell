using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace NovaShell.Services;

/// <summary>Qualcosa che è stato copiato.</summary>
public abstract class Clip
{
    public DateTime Time { get; } = DateTime.Now;
    public string When => Time.Date == DateTime.Today ? Time.ToString("t", Lang.Culture) : Time.ToString("d MMM", Lang.Culture);

    public abstract bool Same(Clip other);
    public abstract bool Matches(string query);
}

public sealed class ClipText(string text) : Clip
{
    public string Text => text;

    /// <summary>L'inizio, su una riga sola.</summary>
    public string Preview { get; } = OneLine(text);

    public override bool Same(Clip other) => other is ClipText t && t.Text == text;
    public override bool Matches(string query) => text.Contains(query, StringComparison.CurrentCultureIgnoreCase);

    private static string OneLine(string text)
    {
        var line = new StringBuilder();
        foreach (char c in text)
        {
            if (!char.IsWhiteSpace(c)) line.Append(c);
            else if (line.Length > 0 && line[^1] != ' ') line.Append(' ');
            if (line.Length >= 200) break;
        }
        return line.ToString();
    }
}

/// <param name="png">Compressa: uno schermo intero altrimenti occuperebbe decine di MB.</param>
public sealed class ClipImage(byte[] png, BitmapSource preview, int width, int height) : Clip
{
    public byte[] Png => png;
    public BitmapSource Preview => preview;
    public string Name => Lang.T("Immagine", "Image");
    public string Size => $"{width} × {height}";

    public override bool Same(Clip other) => other is ClipImage i && i.Png.AsSpan().SequenceEqual(png);
    public override bool Matches(string query) =>
        Name.StartsWith(query, StringComparison.CurrentCultureIgnoreCase) || Size.Contains(query, StringComparison.CurrentCultureIgnoreCase);
}

/// <summary>
/// Gli ultimi testi e immagini copiati, solo in memoria. Quello che un programma segna come riservato,
/// come fanno i gestori di password, non viene nemmeno letto.
/// Gli appunti si leggono su un thread a parte: il programma che li ha riempiti può metterci molto a rispondere.
/// </summary>
public sealed class ClipboardHistory : IDisposable
{
    private const int WM_CLIPBOARDUPDATE = 0x031D;
    private const int MaxItems = 60, MaxImages = 12, MaxText = 1_000_000, MaxPng = 40 << 20;

    [DllImport("user32.dll", SetLastError = true)] private static extern bool AddClipboardFormatListener(IntPtr h);
    [DllImport("user32.dll")] private static extern bool RemoveClipboardFormatListener(IntPtr h);
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);

    private const string CanInclude = "CanIncludeInClipboardHistory";
    private static readonly uint[] Private =
        [RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing"), RegisterClipboardFormat("Clipboard Viewer Ignore")];
    private static readonly uint CanIncludeFormat = RegisterClipboardFormat(CanInclude);

    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private readonly List<Clip> _items = new();
    private Dispatcher? _reader; // null = spenta

    /// <summary>Dal più recente.</summary>
    public IReadOnlyList<Clip> Items => _items;

    public ClipboardHistory() => ApplySettings();

    public void ApplySettings()
    {
        if (Config.Current.ClipboardHistory == (_reader != null)) return;
        if (_reader == null) Start();
        else Stop();
    }

    public void Remove(Clip clip) => _items.Remove(clip);

    private void Start()
    {
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            var dispatcher = _reader = Dispatcher.CurrentDispatcher;
            var source = new HwndSource(new HwndSourceParameters("NovaShellClipboard") { ParentWindow = new IntPtr(-3) }); // solo messaggi
            // Un programma può aggiungere i formati uno alla volta: si aspetta che abbia finito
            int attempts = 0;
            var timer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher) { Interval = TimeSpan.FromMilliseconds(80) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                if (!Read(dispatcher) && ++attempts < 5) timer.Start(); // occupati da un altro programma
            };
            source.AddHook((IntPtr _, int message, IntPtr _, IntPtr _, ref bool _) =>
            {
                if (message != WM_CLIPBOARDUPDATE) return IntPtr.Zero;
                attempts = 0;
                timer.Stop();
                timer.Start();
                return IntPtr.Zero;
            });
            if (!AddClipboardFormatListener(source.Handle)) App.Log($"Appunti non disponibili (errore {Marshal.GetLastWin32Error()})");
            ready.Set();
            Dispatcher.Run();
            RemoveClipboardFormatListener(source.Handle);
            source.Dispose();
        })
        { IsBackground = true, Name = "Appunti" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
    }

    private void Stop()
    {
        _reader?.BeginInvokeShutdown(DispatcherPriority.Send);
        _reader = null;
        _items.Clear();
    }

    public void Dispose() => Stop();

    /// <returns>Falso se conviene riprovare.</returns>
    private bool Read(Dispatcher reader)
    {
        try
        {
            uint number = GetClipboardSequenceNumber();
            if (Private.Any(IsClipboardFormatAvailable)) return true;
            var data = Clipboard.GetDataObject();
            if (data == null) return true;
            if (IsClipboardFormatAvailable(CanIncludeFormat)
                && !(data.GetData(CanInclude) is MemoryStream allowed && allowed.ToArray().Any(b => b != 0))) return true;
            var clip = ReadText(data) ?? ReadImage(data);
            // Cambiati mentre si leggevano: potrebbe essere qualcosa di riservato. Arriva un altro avviso
            if (clip == null || number != GetClipboardSequenceNumber()) return true;
            _ui.BeginInvoke(() =>
            {
                if (_reader == reader) Add(clip);
            });
            return true;
        }
        catch (ExternalException)
        {
            return false;
        }
        catch (Exception ex)
        {
            App.Log($"Appunti non letti: {ex.GetType().Name}"); // senza dettagli: potrebbero contenere ciò che è stato copiato
            return true;
        }
    }

    private static Clip? ReadText(IDataObject data) =>
        data.GetDataPresent(DataFormats.UnicodeText) && data.GetData(DataFormats.UnicodeText) is string text
        && text.Length <= MaxText && !string.IsNullOrWhiteSpace(text) ? new ClipText(text) : null;

    private static Clip? ReadImage(IDataObject data)
    {
        byte[] png;
        if (data.GetDataPresent("PNG") && data.GetData("PNG") is MemoryStream stream) png = stream.ToArray();
        else if (data.GetDataPresent(DataFormats.Bitmap) && data.GetData(DataFormats.Bitmap) is BitmapSource image)
        {
            // Senza trasparenza: spesso quel canale è vuoto, e l'immagine sparirebbe
            png = ScreenShot.Encode(new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0)).ToArray();
        }
        else return null;
        if (png.Length > MaxPng) return null;

        var header = BitmapDecoder.Create(new MemoryStream(png), BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        var preview = new BitmapImage();
        preview.BeginInit();
        preview.StreamSource = new MemoryStream(png);
        preview.CacheOption = BitmapCacheOption.OnLoad;
        // Il lato corto ad almeno 120 punti, quanto serve alla miniatura; quelle piccole restano come sono
        if (header.PixelHeight <= header.PixelWidth) preview.DecodePixelHeight = Math.Min(120, header.PixelHeight);
        else preview.DecodePixelWidth = Math.Min(200, header.PixelWidth);
        preview.EndInit();
        preview.Freeze();
        return new ClipImage(png, preview, header.PixelWidth, header.PixelHeight);
    }

    private void Add(Clip clip)
    {
        _items.RemoveAll(clip.Same);
        _items.Insert(0, clip);
        if (_items.Count > MaxItems) _items.RemoveAt(MaxItems);
        if (clip is ClipImage && _items.OfType<ClipImage>().ElementAtOrDefault(MaxImages) is { } oldest) _items.Remove(oldest);
    }

    /// <summary>Rimette negli appunti qualcosa di già copiato.</summary>
    public static async Task<bool> Copy(Clip clip)
    {
        switch (clip)
        {
            case ClipText text:
                try
                {
                    Clipboard.SetDataObject(text.Text, copy: true);
                    return true;
                }
                catch (ExternalException ex)
                {
                    App.Log("Testo non copiato: un altro programma sta usando gli appunti", ex);
                    return false;
                }
            case ClipImage image:
                var full = await Task.Run(() =>
                {
                    var frame = BitmapFrame.Create(new MemoryStream(image.Png), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    frame.Freeze();
                    return frame;
                });
                return ScreenShot.Copy(full, new MemoryStream(image.Png));
            default:
                return false;
        }
    }

    /// <summary>Incolla nella finestra, appena è di nuovo davanti. Se nel frattempo se ne usa un'altra non fa niente.</summary>
    public static async Task PasteInto(IntPtr window)
    {
        // Con un tasto ancora premuto diventerebbe un'altra combinazione; Invio tenuto premuto andrebbe a capo
        int[] keys = [0x0D, 0x10, 0x11, 0x12, 0x5B, 0x5C];
        for (int i = 0; i < 60; i++)
        {
            if (WindowTools.GetForegroundWindow() == window && !keys.Any(k => (GetAsyncKeyState(k) & 0x8000) != 0))
            {
                await Task.Delay(40); // il tempo di rimettere il cursore nella casella di testo
                if (WindowTools.GetForegroundWindow() == window) WinKeyService.SendPaste();
                return;
            }
            await Task.Delay(20);
        }
    }
}
