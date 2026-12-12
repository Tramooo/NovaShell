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
            _dispatcher.BeginInvoke(Refresh);
    }

    private void Refresh()
    {
        string? path = FindPath();
        var state = (path, path == null ? default : File.GetLastWriteTimeUtc(path));
        if (state == _last) return;

        _last = state;
        CurrentPath = path;
        Theme.ApplyFrom(path);
        Changed?.Invoke();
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
        if (dialog.ShowDialog() != true) return;

        if (!SystemParametersInfo(SPI_SETDESKWALLPAPER, 0, dialog.FileName, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE))
            App.Log($"Sfondo non impostato (errore {Marshal.GetLastWin32Error()}): {dialog.FileName}");
        Refresh();
    }

    public void Dispose() => SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
}
