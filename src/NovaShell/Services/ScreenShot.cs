using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NovaShell.Services;

/// <summary>Immagini dello schermo: prenderle, copiarle negli appunti e salvarle.</summary>
public static class ScreenShot
{
    private const int SRCCOPY = 0x00CC0020, CAPTUREBLT = 0x40000000; // CAPTUREBLT = anche le finestre trasparenti

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, ImageSize, XPerMeter, YPerMeter, Used, Important;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr item);
    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapHeader header, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(IntPtr target, int x, int y, int width, int height, IntPtr source, int sourceX, int sourceY, int operation);

    /// <summary>Quello che si vede adesso in una parte dello schermo, senza il puntatore del mouse.</summary>
    /// <returns>Null se Windows non lo permette, per esempio mentre chiede una conferma da amministratore.</returns>
    public static BitmapSource? Take(int x, int y, int width, int height)
    {
        var header = new BitmapHeader { Size = Marshal.SizeOf<BitmapHeader>(), Width = width, Height = -height, Planes = 1, BitCount = 32 };
        IntPtr screen = GetDC(IntPtr.Zero), dc = CreateCompatibleDC(screen);
        IntPtr bitmap = CreateDIBSection(dc, ref header, 0, out IntPtr bits, IntPtr.Zero, 0);
        try
        {
            if (bitmap == IntPtr.Zero) return null;
            IntPtr before = SelectObject(dc, bitmap);
            bool done = BitBlt(dc, 0, 0, width, height, screen, x, y, SRCCOPY | CAPTUREBLT);
            SelectObject(dc, before);
            if (!done) return null;
            var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, bits, width * height * 4, width * 4);
            image.Freeze();
            return image;
        }
        finally
        {
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            DeleteDC(dc);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    /// <summary>Una parte dell'immagine, copiata: così quella intera si può dimenticare.</summary>
    public static BitmapSource Crop(BitmapSource image, Int32Rect area)
    {
        var part = new WriteableBitmap(new CroppedBitmap(image, area));
        part.Freeze();
        return part;
    }

    /// <returns>Falso se un altro programma tiene occupati gli appunti.</returns>
    public static async Task<bool> Copy(BitmapSource image)
    {
        // Le chat preferiscono il PNG, i programmi più vecchi l'immagine semplice
        return Copy(image, await Task.Run(() => Encode(image)));
    }

    public static bool Copy(BitmapSource image, MemoryStream png)
    {
        var data = new DataObject();
        data.SetImage(image);
        data.SetData("PNG", png, autoConvert: false);
        try
        {
            Clipboard.SetDataObject(data, copy: true);
            return true;
        }
        catch (ExternalException ex)
        {
            App.Log("Immagine non copiata: un altro programma sta usando gli appunti", ex);
            return false;
        }
    }

    public static MemoryStream Encode(BitmapSource image)
    {
        var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(image) } };
        var stream = new MemoryStream();
        encoder.Save(stream);
        stream.Position = 0;
        return stream;
    }

    /// <summary>Salva nella cartella degli screenshot di Windows.</summary>
    /// <returns>Il file, o null se non si è potuto scrivere.</returns>
    public static Task<string?> Save(BitmapSource image)
    {
        string name = Lang.T("Cattura", "Capture");
        return Task.Run(() => Write(image, KnownFolder.Screenshots, name));
    }

    /// <summary>Apre l'immagine con il programma predefinito. Non salvata, passa da un file temporaneo.</summary>
    public static async Task Open(BitmapSource image, string? file)
    {
        string name = Lang.T("Cattura", "Capture");
        file ??= await Task.Run(() =>
        {
            string folder = Path.Combine(Path.GetTempPath(), "NovaShell");
            try
            {
                if (Directory.Exists(folder))
                    foreach (string old in Directory.GetFiles(folder, "*.png")) File.Delete(old);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // ancora aperta altrove: si toglie la prossima volta
            }
            return Write(image, folder, name);
        });
        if (file == null) return;
        try
        {
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            App.Log("Cattura non aperta", ex);
        }
    }

    private static string? Write(BitmapSource image, string folder, string name)
    {
        try
        {
            Directory.CreateDirectory(folder);
            string start = Path.Combine(folder, $"{name} {DateTime.Now:yyyy-MM-dd HH.mm.ss}"), path = start + ".png";
            for (int i = 2; File.Exists(path); i++) path = $"{start} ({i}).png";
            using var stream = Encode(image);
            using var file = File.Create(path);
            stream.CopyTo(file);
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Log("Cattura non salvata", ex);
            return null;
        }
    }
}
