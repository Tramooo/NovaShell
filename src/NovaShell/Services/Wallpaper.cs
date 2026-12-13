using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace NovaShell.Services;

public static class ImageLoader
{
    /// <summary>Carica un'immagine ridotta alla larghezza richiesta, senza tenere bloccato il file.</summary>
    public static BitmapSource Load(string path, int decodeWidth)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = decodeWidth;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }
}

/// <summary>
/// Lo sfondo è quello impostato in Windows: NovaShell lo legge e, quando lo cambi da qui, lo salva lì.
/// Così resta lo stesso anche tornando a explorer.
/// </summary>
public sealed class WallpaperService : IDisposable
{
    private const int SPI_GETDESKWALLPAPER = 0x73, SPI_SETDESKWALLPAPER = 0x14;
    private const int SPIF_UPDATEINIFILE = 1, SPIF_SENDCHANGE = 2;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SystemParametersInfo(int action, int param, StringBuilder buffer, int flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SystemParametersInfo(int action, int param, string path, int flags);

    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private (string? path, DateTime modified) _last;

    public string? CurrentPath { get; private set; }

    public event Action? Changed;

    public WallpaperService()
    {
        Refresh();
        SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
    }

    private void OnPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.Desktop or UserPreferenceCategory.General)
            _dispatcher.BeginInvoke(() => Refresh());
    }

    /// <summary>Falso se lo sfondo è quello di prima.</summary>
    private bool Refresh()
    {
        string? path = FindPath();
        var state = (path, path == null ? default : File.GetLastWriteTimeUtc(path));
        if (state == _last) return false;

        _last = state;
        CurrentPath = path;
        Theme.ApplyFrom(path);
        Changed?.Invoke();
        return true;
    }

    /// <summary>Ricalcola i colori dopo un cambio nelle impostazioni.</summary>
    public void ReapplyColors()
    {
        Theme.ApplyFrom(CurrentPath);
        Changed?.Invoke();
    }

    private static string? FindPath()
    {
        var buffer = new StringBuilder(1024);
        if (SystemParametersInfo(SPI_GETDESKWALLPAPER, buffer.Capacity, buffer, 0) && File.Exists(buffer.ToString()))
            return buffer.ToString();

        // Copia che Windows tiene dello sfondo attuale
        string copy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Microsoft\Windows\Themes\TranscodedWallpaper");
        return File.Exists(copy) ? copy : null;
    }

    /// <summary>Fa scegliere un'immagine e la imposta come sfondo di Windows.</summary>
    public void Choose()
    {
        var dialog = new OpenFileDialog
        {
            Title = Lang.T("Scegli lo sfondo", "Choose a wallpaper"),
            Filter = Lang.T("Immagini", "Images") + "|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        };
        if (dialog.ShowDialog() == true) _ = SetAsync(dialog.FileName);
    }

    /// <summary>Lo imposta in Windows, che avvisa tutti i programmi: può volerci un momento.</summary>
    public async Task SetAsync(string path)
    {
        _previewing = false; // i colori provati sono già i suoi
        int error = await Task.Run(() =>
            SystemParametersInfo(SPI_SETDESKWALLPAPER, 0, path, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE) ? 0 : Marshal.GetLastWin32Error());
        if (error != 0) App.Log($"Sfondo non impostato (errore {error}): {path}");
        if (!Refresh()) Theme.EndTry(CurrentPath);
    }

    // ---------- Scelta dal launcher ----------

    private bool _previewing;

    public void Preview(BitmapSource image)
    {
        _previewing = true;
        Theme.Try(image);
    }

    public void EndPreview()
    {
        if (!_previewing) return;
        _previewing = false;
        Theme.EndTry(CurrentPath);
    }

    /// <summary>Le immagini tra cui scegliere, con quella attuale per prima.</summary>
    public static List<string> Available(string? current)
    {
        const int most = 300;
        string chosen = Config.Current.WallpaperFolder;
        string pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        string windows = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Web\Wallpaper");
        string[] folders = chosen.Length > 0 ? [chosen] : [Path.Combine(pictures, "Wallpapers"), Path.Combine(pictures, "Sfondi"), windows];
        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true };
        try
        {
            return folders.Where(Directory.Exists).SelectMany(f => Directory.EnumerateFiles(f, "*", options))
                .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".bmp")
                .Where(f => !f.StartsWith(windows, StringComparison.OrdinalIgnoreCase) || new FileInfo(f).Length > 100_000) // Windows ci tiene anche un'anteprima minuscola
                .Take(most)
                .OrderByDescending(f => string.Equals(f, current, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        catch (IOException ex)
        {
            App.Log("Cartella degli sfondi non leggibile", ex);
            return [];
        }
    }

    public void Dispose() => SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
}
