using System.Runtime.InteropServices;
using static NovaShell.Services.WindowTools;

namespace NovaShell.Tiling;

/// <summary>
/// Copia in diretta di quello che c'è dentro la cornice: sfondo e finestre, disegnati dalla scheda grafica con la stessa
/// tecnica delle anteprime di Windows. Copre le finestre vere mentre cambiano posto e misura, così l'utente vede
/// solo i bordi che scorrono, con il contenuto sempre a grandezza naturale.
/// Va creato, usato e distrutto sullo stesso thread.
/// </summary>
internal sealed class WindowStage : IDisposable
{
    private const int WS_POPUP = unchecked((int)0x80000000);
    private const int WS_EX_TOPMOST = 8, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000,
                      WS_EX_NOREDIRECTIONBITMAP = 0x200000, WS_EX_NOACTIVATE = 0x8000000;
    private const uint SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;
    internal const int TNP_RECTDESTINATION = 1, TNP_RECTSOURCE = 2, TNP_OPACITY = 4, TNP_VISIBLE = 8;

    [StructLayout(LayoutKind.Sequential)]
    internal struct ThumbnailProperties
    {
        public int Flags;
        public PixelRect Destination, Source;
        public byte Opacity;
        public int Visible, SourceClientAreaOnly;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PixelSize { public int Width, Height; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message { public IntPtr Window; public uint Id; public IntPtr WParam, LParam; public uint Time; public int X, Y, Extra; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(int exStyle, string className, string title, int style, int x, int y, int width, int height,
                                                IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string? className, string? title);
    [DllImport("user32.dll")] private static extern bool PeekMessage(out Message message, IntPtr h, uint min, uint max, uint remove);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref Message message);
    [DllImport("dwmapi.dll")] internal static extern int DwmRegisterThumbnail(IntPtr destination, IntPtr source, out IntPtr thumbnail);
    [DllImport("dwmapi.dll")] internal static extern int DwmUnregisterThumbnail(IntPtr thumbnail);
    [DllImport("dwmapi.dll")] internal static extern int DwmUpdateThumbnailProperties(IntPtr thumbnail, ref ThumbnailProperties properties);
    [DllImport("dwmapi.dll")] private static extern int DwmQueryThumbnailSourceSize(IntPtr thumbnail, out PixelSize size);

    private sealed class Layer
    {
        public IntPtr Window, Thumbnail;
        public IntPtr Snapshot; // immagine ferma sotto la copia in diretta, se c'è
        public int MarginLeft, MarginTop; // bordo invisibile: le coordinate della copia partono da lì
    }

    private readonly PixelRect _area;
    private readonly List<Layer> _layers = new(); // dal fondo alla cima
    private IntPtr _window, _below;

    private WindowStage(PixelRect area) => _area = area;

    /// <returns>Null se Windows non permette di copiare lo sfondo o una delle finestre.</returns>
    /// <param name="snapshots">Immagini ferme da mettere sotto le finestre che si stringono.</param>
    public static WindowStage? Create(PixelRect area, IReadOnlyDictionary<IntPtr, WindowSnapshot> snapshots)
    {
        var stage = new WindowStage(area);
        // Senza superficie propria: si vedono solo le copie, e i clic passano sotto
        stage._window = CreateWindowEx(
            WS_EX_TOPMOST | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_LAYERED | WS_EX_NOREDIRECTIONBITMAP | WS_EX_NOACTIVATE,
            "Static", "NovaShell Movimento", WS_POPUP, area.Left, area.Top, area.Width, area.Height,
            IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);

        IntPtr lowestTopmost = IntPtr.Zero;
        bool complete = stage._window != IntPtr.Zero && stage.AddDesktop();
        var windows = complete ? NativeWindows.AllVisible() : [];
        foreach (IntPtr h in windows.Where(NativeWindows.IsTopmost))
            if (h != stage._window) lowestTopmost = h;
        foreach (IntPtr h in Enumerable.Reverse(windows))
        {
            if (!complete) break;
            // Quelle sempre in primo piano (barra, pannelli, video staccati) restano davanti da sole
            if (NativeWindows.IsTopmost(h) || NativeWindows.IsDesktop(h) || NativeWindows.IsIconic(h) || NativeWindows.IsCloaked(h)) continue;
            if (!Intersects(NativeWindows.VisibleRect(h), area)) continue;
            complete = stage.Add(h, snapshots.GetValueOrDefault(h));
        }
        if (!complete)
        {
            stage.Dispose();
            return null;
        }

        stage.SetOpacity(1);
        stage.DrawStill(_ => false);
        stage._below = lowestTopmost == IntPtr.Zero ? Topmost : lowestTopmost;
        return stage;
    }

    /// <summary>Lo mette davanti alle finestre, dopo che sono state disegnate dove l'utente le vede.</summary>
    public void Show() =>
        SetWindowPos(_window, _below, _area.Left, _area.Top, _area.Width, _area.Height, SWP_NOACTIVATE | SWP_SHOWWINDOW);

    private bool AddDesktop()
    {
        IntPtr desktop = FindWindow("Progman", null);
        if (desktop == IntPtr.Zero) desktop = FindWindow(null, "NovaShell Sfondo"); // senza explorer lo sfondo è di NovaShell
        if (desktop == IntPtr.Zero || DwmRegisterThumbnail(_window, desktop, out IntPtr thumbnail) != 0) return false;
        _layers.Add(new Layer { Thumbnail = thumbnail });
        var origin = NativeWindows.FullRect(desktop);
        Update(thumbnail, new PixelRect { Right = _area.Width, Bottom = _area.Height }, _area.Left - origin.Left, _area.Top - origin.Top);
        return true;
    }

    /// <summary>Aggiunge una finestra in cima, se non c'è già.</summary>
    public bool Add(IntPtr h, WindowSnapshot? snapshot = null)
    {
        if (_layers.Any(l => l.Window == h)) return true;
        if (NativeWindows.IsProtected(h)) return false;
        // Le copie si sovrappongono nell'ordine in cui si registrano
        IntPtr still = IntPtr.Zero;
        if (snapshot != null && DwmRegisterThumbnail(_window, snapshot.Window, out still) != 0) still = IntPtr.Zero;
        if (DwmRegisterThumbnail(_window, h, out IntPtr thumbnail) != 0)
        {
            if (still != IntPtr.Zero) DwmUnregisterThumbnail(still);
            return false;
        }
        var (full, seen) = (NativeWindows.FullRect(h), NativeWindows.VisibleRect(h));
        _layers.Add(new Layer
        {
            Window = h, Thumbnail = thumbnail, Snapshot = still,
            MarginLeft = Math.Clamp(seen.Left - full.Left, 0, 30), MarginTop = Math.Clamp(seen.Top - full.Top, 0, 30),
        });
        return true;
    }

    /// <summary>La porta davanti alle altre e la mostra lì.</summary>
    public void Raise(IntPtr h, PixelRect at)
    {
        if (_layers.FirstOrDefault(l => l.Window == h) is not { } layer || DwmRegisterThumbnail(_window, h, out IntPtr thumbnail) != 0) return;
        IntPtr before = layer.Thumbnail;
        layer.Thumbnail = thumbnail;
        Draw(layer, at);
        DwmUnregisterThumbnail(before); // solo ora, altrimenti per un fotogramma non ci sarebbe
    }

    /// <summary>Le finestre ferme: alcune intanto si chiudono o si riducono a icona.</summary>
    public void DrawStill(Func<IntPtr, bool> isMoving)
    {
        foreach (var layer in _layers)
        {
            if (layer.Window == IntPtr.Zero || isMoving(layer.Window)) continue;
            if (NativeWindows.IsWindowVisible(layer.Window) && !NativeWindows.IsIconic(layer.Window)) Draw(layer, NativeWindows.VisibleRect(layer.Window));
            else
            {
                Hide(layer.Thumbnail);
                if (layer.Snapshot != IntPtr.Zero) Hide(layer.Snapshot);
            }
        }
    }

    /// <summary>La finestra com'è adesso, spostata in verticale.</summary>
    public void DrawMoved(IntPtr h, int down)
    {
        if (_layers.FirstOrDefault(l => l.Window == h) is not { } layer) return;
        if (!NativeWindows.IsWindowVisible(h) || NativeWindows.IsIconic(h))
        {
            Hide(layer.Thumbnail);
            return;
        }
        var at = NativeWindows.VisibleRect(h);
        (at.Top, at.Bottom) = (at.Top + down, at.Bottom + down);
        Draw(layer, at);
    }

    /// <summary>Mostra la finestra in quel rettangolo, senza ridurla né ingrandirla: se è più grande si vede la parte in alto a sinistra.</summary>
    /// <param name="opacity">Quanto la copia in diretta copre l'immagine ferma.</param>
    public void Draw(IntPtr h, PixelRect at, double opacity = 1)
    {
        if (_layers.FirstOrDefault(l => l.Window == h) is { } layer) Draw(layer, at, opacity);
    }

    private void Draw(Layer layer, PixelRect at, double opacity = 1)
    {
        if (layer.Snapshot == IntPtr.Zero) opacity = 1;
        if (opacity < 1) Draw(layer, layer.Snapshot, at, 1);
        Draw(layer, layer.Thumbnail, at, opacity);
        // Solo dopo: ogni chiamata può finire in un fotogramma diverso, e sotto si vedrebbe lo sfondo
        if (opacity >= 1 && layer.Snapshot != IntPtr.Zero) Hide(layer.Snapshot);
    }

    private void Draw(Layer layer, IntPtr thumbnail, PixelRect at, double opacity)
    {
        if (DwmQueryThumbnailSourceSize(thumbnail, out var size) != 0) return;
        int x = at.Left - _area.Left, y = at.Top - _area.Top;
        Update(thumbnail, new PixelRect
        { Left = x, Top = y, Right = x + Math.Min(at.Width, size.Width), Bottom = y + Math.Min(at.Height, size.Height) },
            layer.MarginLeft, layer.MarginTop, opacity * NativeWindows.OpacityOf(layer.Window));
    }

    private static void Update(IntPtr thumbnail, PixelRect destination, int sourceX, int sourceY, double opacity = 1)
    {
        var properties = new ThumbnailProperties
        {
            Flags = TNP_RECTDESTINATION | TNP_RECTSOURCE | TNP_OPACITY | TNP_VISIBLE,
            Opacity = (byte)Math.Round(255 * Math.Clamp(opacity, 0, 1)),
            Destination = destination,
            Source = new PixelRect
            { Left = sourceX, Top = sourceY, Right = sourceX + destination.Width, Bottom = sourceY + destination.Height },
            Visible = destination.Width > 0 && destination.Height > 0 ? 1 : 0,
        };
        DwmUpdateThumbnailProperties(thumbnail, ref properties);
    }

    private static void Hide(IntPtr thumbnail)
    {
        var properties = new ThumbnailProperties { Flags = TNP_VISIBLE };
        DwmUpdateThumbnailProperties(thumbnail, ref properties);
    }

    public void SetOpacity(double opacity) =>
        SetLayeredWindowAttributes(_window, 0, (byte)Math.Round(255 * Math.Clamp(opacity, 0, 1)), 2);

    public static bool Intersects(PixelRect a, PixelRect b) =>
        a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom;

    /// <summary>Le finestre, anche queste, devono rispondere ai messaggi di Windows.</summary>
    public static void PumpMessages()
    {
        while (PeekMessage(out var message, IntPtr.Zero, 0, 0, 1)) DispatchMessage(ref message);
    }

    public void Dispose()
    {
        foreach (var layer in _layers)
        {
            DwmUnregisterThumbnail(layer.Thumbnail);
            if (layer.Snapshot != IntPtr.Zero) DwmUnregisterThumbnail(layer.Snapshot);
        }
        _layers.Clear();
        if (_window != IntPtr.Zero) DestroyWindow(_window);
        _window = IntPtr.Zero;
    }
}
