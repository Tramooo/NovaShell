using System.Runtime.InteropServices;
using static NovaShell.Services.WindowTools;

namespace NovaShell.Tiling;

/// <summary>
/// Immagine ferma di una finestra prima che si stringa. Sta sotto la sua copia in diretta, che le compare sopra
/// sfumando quando il programma si è ridisegnato. È una finestra fuori dallo schermo, perché
/// <see cref="WindowStage"/> sa disegnare solo finestre. Va distrutta sul thread che l'ha creata.
/// </summary>
internal sealed class WindowSnapshot : IDisposable
{
    private const int WS_POPUP = unchecked((int)0x80000000);
    private const int WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x8000000;
    private const int FarAway = -32000, CornerRadius = 8;
    private const int LongestPrint = 80;

    [StructLayout(LayoutKind.Sequential)]
    private struct Pair { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, ImageSize, XPerMeter, YPerMeter, Used, Important;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(int exStyle, string className, string title, int style, int x, int y, int width, int height,
                                                IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int command);
    [DllImport("user32.dll")] private static extern bool IsHungAppWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
    [DllImport("user32.dll")]
    private static extern bool UpdateLayeredWindow(IntPtr h, IntPtr screen, ref Pair position, ref Pair size, IntPtr source, ref Pair origin,
                                                   uint key, ref uint blend, uint flags);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapHeader header, uint usage, out IntPtr bits, IntPtr section, uint offset);

    public IntPtr Window { get; private set; }

    /// <summary>Da quando la copia in diretta, già ridisegnata, le sta comparendo sopra; 0 se deve ancora iniziare.</summary>
    public long CoveredAt;

    private WindowSnapshot() { }

    /// <returns>Null se la finestra non si lascia copiare, o non risponde in tempo.</returns>
    public static WindowSnapshot? Take(IntPtr h)
    {
        if (IsHungAppWindow(h) || NativeWindows.IsProtected(h)) return null;
        var full = NativeWindows.FullRect(h);
        if (full.Width <= 0 || full.Height <= 0) return null;

        // Si disegna il programma, quando può: chi è occupato non deve bloccare l'animazione
        var printing = Task.Run(() => Print(h, full));
        if (!printing.Wait(LongestPrint))
        {
            printing.ContinueWith(late => DeleteObject(late.Result), TaskContinuationOptions.OnlyOnRanToCompletion);
            return null;
        }
        IntPtr bitmap = printing.Result;
        if (bitmap == IntPtr.Zero) return null;

        var snapshot = new WindowSnapshot
        {
            Window = CreateWindowEx(WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
                "Static", "NovaShell Immagine", WS_POPUP, FarAway, FarAway, full.Width, full.Height,
                IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero),
        };
        IntPtr dc = CreateCompatibleDC(IntPtr.Zero), before = SelectObject(dc, bitmap);
        var (position, size, origin) = (new Pair { X = FarAway, Y = FarAway }, new Pair { X = full.Width, Y = full.Height }, new Pair());
        uint blend = 0x01FF0000; // trasparenza presa dai pixel
        bool done = UpdateLayeredWindow(snapshot.Window, IntPtr.Zero, ref position, ref size, dc, ref origin, 0, ref blend, 2);
        SelectObject(dc, before);
        DeleteDC(dc);
        DeleteObject(bitmap);
        if (done)
        {
            ShowWindow(snapshot.Window, NativeWindows.SW_SHOWNOACTIVATE);
            return snapshot;
        }
        snapshot.Dispose();
        return null;
    }

    private static IntPtr Print(IntPtr h, PixelRect full)
    {
        var header = new BitmapHeader
        { Size = Marshal.SizeOf<BitmapHeader>(), Width = full.Width, Height = -full.Height, Planes = 1, BitCount = 32 };
        IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
        IntPtr bitmap = CreateDIBSection(dc, ref header, 0, out IntPtr bits, IntPtr.Zero, 0);
        if (bitmap != IntPtr.Zero)
        {
            IntPtr before = SelectObject(dc, bitmap);
            bool done = PrintWindow(h, dc, 2); // 2 = anche il contenuto disegnato dalla scheda grafica
            SelectObject(dc, before);
            GdiFlush();
            if (done) MakeOpaque(bits, full, NativeWindows.VisibleRect(h));
            else
            {
                DeleteObject(bitmap);
                bitmap = IntPtr.Zero;
            }
        }
        DeleteDC(dc);
        return bitmap;
    }

    /// <summary>I programmi lasciano la trasparenza a caso: qui tutto è pieno, tranne gli angoli arrotondati.</summary>
    private static unsafe void MakeOpaque(IntPtr bits, PixelRect full, PixelRect seen)
    {
        var pixels = new Span<uint>((void*)bits, full.Width * full.Height);
        for (int i = 0; i < pixels.Length; i++) pixels[i] |= 0xFF000000;

        int left = Math.Max(0, seen.Left - full.Left), top = Math.Max(0, seen.Top - full.Top);
        int right = Math.Min(full.Width, seen.Right - full.Left), bottom = Math.Min(full.Height, seen.Bottom - full.Top);
        if (right - left < 2 * CornerRadius || bottom - top < 2 * CornerRadius) return;
        for (int y = 0; y < CornerRadius; y++)
        {
            for (int x = 0; x < CornerRadius; x++)
            {
                double dx = CornerRadius - x - 0.5, dy = CornerRadius - y - 0.5;
                if (dx * dx + dy * dy <= CornerRadius * CornerRadius) continue;
                pixels[(top + y) * full.Width + left + x] = pixels[(top + y) * full.Width + right - 1 - x] = 0;
                pixels[(bottom - 1 - y) * full.Width + left + x] = pixels[(bottom - 1 - y) * full.Width + right - 1 - x] = 0;
            }
        }
    }

    public void Dispose()
    {
        if (Window != IntPtr.Zero) DestroyWindow(Window);
        Window = IntPtr.Zero;
    }
}
