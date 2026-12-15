using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NovaShell.Services;

namespace NovaShell.Files;

public enum FileKind { Folder, Image, Video, Audio, Pdf, Text, Archive, Program, Other }

/// <summary>Simboli per tipo, e le immagini vere (miniature, icone dei programmi) caricate a parte solo per ciò che si vede.</summary>
public static class FileIcons
{
    private static readonly Dictionary<string, FileKind> _kinds = new(StringComparer.OrdinalIgnoreCase);

    static FileIcons()
    {
        void Add(FileKind kind, string extensions)
        {
            foreach (string extension in extensions.Split(' ')) _kinds["." + extension] = kind;
        }
        Add(FileKind.Image, "jpg jpeg jfif png gif bmp webp tif tiff heic heif avif ico svg raw cr2 nef arw dng");
        Add(FileKind.Video, "mp4 mkv avi mov wmv webm m4v mpg mpeg ts flv");
        Add(FileKind.Audio, "mp3 wav flac ogg m4a aac wma opus");
        Add(FileKind.Pdf, "pdf");
        Add(FileKind.Text, "txt md log json xml yml yaml csv ini cfg conf toml html htm css js ts tsx jsx cs cpp c h hpp py java kt rs go rb php sh ps1 bat cmd sql reg lua xaml csproj sln srt");
        Add(FileKind.Archive, "zip rar 7z tar gz bz2 xz iso cab");
        Add(FileKind.Program, "exe lnk msi url appref-ms scr");
        _kinds[".ts"] = FileKind.Text;
    }

    public static FileKind KindOf(FileItem item) => item.IsFolder ? FileKind.Folder : _kinds.GetValueOrDefault(item.Extension, FileKind.Other);

    public static string Glyph(FileKind kind) => kind switch
    {
        FileKind.Folder => "",
        FileKind.Image => "",
        FileKind.Video => "",
        FileKind.Audio => "",
        FileKind.Pdf => "",
        FileKind.Text => "",
        FileKind.Archive => "",
        FileKind.Program => "",
        _ => "",
    };

    public static string TypeName(FileItem item) => KindOf(item) switch
    {
        FileKind.Folder => Lang.T("Cartella", "Folder"),
        FileKind.Image => Lang.T("Immagine", "Image") + Suffix(item),
        FileKind.Video => "Video" + Suffix(item),
        FileKind.Audio => "Audio" + Suffix(item),
        FileKind.Pdf => "PDF",
        FileKind.Text => Lang.T("Testo", "Text") + Suffix(item),
        FileKind.Archive => Lang.T("Archivio", "Archive") + Suffix(item),
        FileKind.Program when item.Extension is ".lnk" or ".url" or ".appref-ms" => Lang.T("Collegamento", "Shortcut"),
        FileKind.Program => Lang.T("Programma", "Program"),
        _ => item.Extension.Length > 1 ? $"File {item.Extension[1..].ToUpperInvariant()}" : "File",
    };

    private static string Suffix(FileItem item) => " " + item.Extension[1..].ToUpperInvariant();

    public static string SizeText(long bytes)
    {
        string[] units = [bytes == 1 ? "byte" : Lang.T("byte", "bytes"), "KB", "MB", "GB", "TB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1000 && unit < units.Length - 1) (value, unit) = (value / 1024, unit + 1);
        return value.ToString(unit == 0 || value >= 10 ? "0" : "0.#", Lang.Culture) + " " + units[unit];
    }

    // ---------- Immagini vere ----------

    private sealed record Request(FileItem Item, int Size, Action<ImageSource?> Ready, Dispatcher Dispatcher, Func<bool> Wanted);

    private const int MostCached = 250;
    private static readonly Stack<Request> _requests = new(); // l'ultima chiesta è quella che si sta guardando
    private static readonly Dictionary<string, ImageSource?> _cache = new();
    private static readonly Queue<string> _oldest = new();
    private static bool _started;

    /// <summary>Se per questo file c'è qualcosa di meglio del simbolo. Ciò che sta solo su OneDrive no: leggerlo lo scaricherebbe.</summary>
    public static bool HasPicture(FileItem item) =>
        !item.IsOnlineOnly && KindOf(item) is FileKind.Image or FileKind.Video or FileKind.Program;

    private static string KeyOf(FileItem item, int size) => $"{item.Path}|{item.Modified.Ticks}|{size}";

    public static bool TryGet(FileItem item, int size, out ImageSource? picture)
    {
        lock (_requests) return _cache.TryGetValue(KeyOf(item, size), out picture);
    }

    /// <summary>Chiusa l'ultima finestra le immagini non servono più.</summary>
    public static void Forget()
    {
        lock (_requests)
        {
            _cache.Clear();
            _oldest.Clear();
        }
    }

    /// <param name="wanted">Chiesto da un altro thread subito prima di caricarla: se intanto è uscita dalla vista si salta.</param>
    public static void Load(FileItem item, int size, Action<ImageSource?> ready, Func<bool> wanted)
    {
        lock (_requests)
        {
            _requests.Push(new Request(item, size, ready, Dispatcher.CurrentDispatcher, wanted));
            Monitor.Pulse(_requests);
            if (_started) return;
            _started = true;
        }
        for (int i = 0; i < 2; i++)
        {
            var thread = new Thread(Work) { IsBackground = true, Name = "Miniature" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }
    }

    private static void Work()
    {
        while (true)
        {
            Request request;
            lock (_requests)
            {
                while (_requests.Count == 0) Monitor.Wait(_requests);
                request = _requests.Pop();
            }
            if (!request.Wanted()) continue;
            string key = KeyOf(request.Item, request.Size);
            ImageSource? picture;
            bool known;
            lock (_requests) known = _cache.TryGetValue(key, out picture);
            if (!known)
            {
                picture = Picture(request.Item, request.Size);
                lock (_requests)
                {
                    if (_cache.TryAdd(key, picture)) _oldest.Enqueue(key);
                    while (_oldest.Count > MostCached) _cache.Remove(_oldest.Dequeue());
                }
            }
            request.Dispatcher.BeginInvoke(DispatcherPriority.Background, () => request.Ready(picture));
        }
    }

    private static ImageSource? Picture(FileItem item, int size) => KindOf(item) == FileKind.Program
        ? AppCatalog.LoadIcon(item.Path)
        : Thumbnail(item.Path, size);

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(long size, uint flags, out IntPtr bitmap);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bitmap
    {
        public int Type, Width, Height, Stride;
        public ushort Planes, BitsPerPixel;
        public IntPtr Bits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public int HeaderSize, Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, ImageSize;
        public int PixelsX, PixelsY;
        public uint Used, Important;
    }

    [DllImport("gdi32.dll")]
    private static extern int GetObject(IntPtr handle, int size, out Bitmap bitmap);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(IntPtr context, IntPtr bitmap, uint start, uint lines, byte[] pixels, ref BitmapInfo info, uint usage);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr window, IntPtr context);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);

    /// <summary>La miniatura di Windows: già girata come la foto, e tenuta da lui per la volta dopo. Null se non ce n'è una.</summary>
    public static BitmapSource? Thumbnail(string path, int size)
    {
        const uint thumbnailOnly = 8, biggerOk = 1;
        IntPtr handle = IntPtr.Zero;
        try
        {
            var factory = (IShellItemImageFactory)ShellItems.Of(path);
            if (factory.GetImage(((long)size << 32) | (uint)size, thumbnailOnly | biggerOk, out handle) != 0) return null;
            if (GetObject(handle, Marshal.SizeOf<Bitmap>(), out var bitmap) == 0 || bitmap.BitsPerPixel != 32) return null;

            int width = bitmap.Width, height = bitmap.Height, stride = width * 4;
            var pixels = new byte[stride * height];
            // Altezza negativa: la prima riga è quella in alto. Leggendo la memoria a mano non si può sapere: la miniatura
            // appena creata e quella ripresa dalla cache di Windows sono scritte in versi opposti, e si dichiarano uguali
            var info = new BitmapInfo { HeaderSize = Marshal.SizeOf<BitmapInfo>(), Width = width, Height = -height, Planes = 1, BitCount = 32 };
            var screen = GetDC(IntPtr.Zero);
            int lines = GetDIBits(screen, handle, 0, (uint)height, pixels, ref info, 0);
            ReleaseDC(IntPtr.Zero, screen);
            if (lines != height) return null;
            bool hasAlpha = false;
            for (int i = 3; i < pixels.Length && !hasAlpha; i += 4) hasAlpha = pixels[i] != 0;
            var image = BitmapSource.Create(width, height, 96, 96, hasAlpha ? PixelFormats.Pbgra32 : PixelFormats.Bgr32, null, pixels, stride);
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is COMException or System.IO.IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null; // file rovinato, o sparito nel frattempo
        }
        finally
        {
            if (handle != IntPtr.Zero) DeleteObject(handle);
        }
    }
}
