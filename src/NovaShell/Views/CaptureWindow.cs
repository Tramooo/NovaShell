using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ManagedShell.AppBar;
using NovaShell.Services;
using NovaShell.Tiling;

namespace NovaShell.Views;

/// <summary>
/// La scelta di cosa catturare: lo schermo si ferma e si scurisce, e si trascina una zona o si clicca una finestra.
/// Con T si prende il testo invece dell'immagine. Ce n'è una per schermo, tutte aperte insieme. Le misure sono in pixel, con l'origine nell'angolo dello schermo.
/// </summary>
internal sealed class CaptureWindow : Window
{
    private const double Darkness = 0.5;

    private sealed class Surface(Action<DrawingContext> draw) : FrameworkElement
    {
        protected override void OnRender(DrawingContext dc) => draw(dc);
    }

    private static List<CaptureWindow> _open = new();
    private static Action<BitmapSource, IntPtr, bool>? _taken;
    private static bool _text; // si vuole il testo, non l'immagine
    private static IntPtr _before;

    private readonly AppBarScreen _screen;
    private readonly BitmapSource _image;
    private readonly List<Rect> _windows; // dalla più vicina
    private readonly Surface _surface;
    private Rect _chosen;
    private Point? _pressed;
    private bool _dragging;

    /// <param name="taken">L'immagine scelta, lo schermo da cui viene e se se ne vuole il testo. Non viene chiamata se si annulla.</param>
    public static void Start(IEnumerable<AppBarScreen> screens, Action<BitmapSource, IntPtr, bool> taken)
    {
        if (_open.Count > 0)
        {
            Finish();
            return;
        }
        (_taken, _text) = (taken, false);
        _before = WindowTools.GetForegroundWindow();
        // Prima si fotografano tutti, poi si coprono
        foreach (var screen in screens)
        {
            var bounds = screen.Bounds;
            if (ScreenShot.Take(bounds.Left, bounds.Top, bounds.Width, bounds.Height) is { } image) _open.Add(new CaptureWindow(screen, image));
        }
        if (_open.Count == 0)
        {
            App.Log("Cattura non riuscita: Windows non ha dato l'immagine dello schermo");
            return;
        }
        foreach (var window in _open) window.Reveal();
        IntPtr monitor = NativeWindows.MonitorOfCursor();
        var first = _open.FirstOrDefault(w => w._screen.HMonitor == monitor) ?? _open[0];
        NativeWindows.Focus(WindowTools.HandleOf(first));
    }

    private static void Finish()
    {
        var windows = _open;
        _open = new();
        foreach (var window in windows) window.Close();
        if (NativeWindows.IsWindow(_before) && NativeWindows.IsWindowVisible(_before)) NativeWindows.Focus(_before);
    }

    private CaptureWindow(AppBarScreen screen, BitmapSource image)
    {
        (_screen, _image) = (screen, image);
        var whole = new Rect(0, 0, image.PixelWidth, image.PixelHeight);
        _windows = NativeWindows.AllVisible().Where(h => NativeWindows.IsAppWindow(h) && !NativeWindows.IsIconic(h)).Select(h =>
        {
            var seen = NativeWindows.VisibleRect(h);
            if (seen.Width <= 0 || seen.Height <= 0) return Rect.Empty;
            return Rect.Intersect(whole, new Rect(seen.Left - screen.Bounds.Left, seen.Top - screen.Bounds.Top, seen.Width, seen.Height));
        }).Where(r => !r.IsEmpty && r.Width >= 1 && r.Height >= 1).ToList();

        Title = "NovaShell Cattura";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Background = Brushes.Black;
        Cursor = Cursors.Cross;
        Content = _surface = new Surface(Draw);
        RenderOptions.SetBitmapScalingMode(_surface, BitmapScalingMode.NearestNeighbor);
        WindowTools.HideFromAltTab(this);
        var (x, y) = NativeWindows.Cursor();
        _chosen = Under(new Point(x - screen.Bounds.Left, y - screen.Bounds.Top));

        // Passando a un altro programma, per esempio con Alt+Tab, si rinuncia; da uno schermo all'altro no
        Deactivated += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (_open.Contains(this) && !_open.Any(w => w.IsActive)) Finish();
        });
    }

    private void Reveal()
    {
        var bounds = _screen.Bounds;
        IntPtr handle = WindowTools.HandleOf(this);
        WindowTools.Cloak(handle, true); // finché non è disegnata si vedrebbe nera
        WindowTools.Place(this, WindowTools.Topmost, bounds.Left, bounds.Top, bounds.Width, bounds.Height);
        Show();
        // Di nuovo: passando a uno schermo con un altro ingrandimento WPF cambia la misura
        WindowTools.Place(this, WindowTools.Topmost, bounds.Left, bounds.Top, bounds.Width, bounds.Height);
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => WindowTools.Cloak(handle, false));
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!_open.Contains(this)) return;
        e.Cancel = true; // Alt+F4 su una le chiude tutte
        Dispatcher.BeginInvoke(Finish);
    }

    private Rect Whole => new(0, 0, _image.PixelWidth, _image.PixelHeight);

    /// <summary>La finestra sotto il mouse, o tutto lo schermo se lì non ce n'è.</summary>
    private Rect Under(Point point)
    {
        foreach (var window in _windows)
            if (window.Contains(point)) return window;
        return Whole;
    }

    private void Accept(Rect area)
    {
        area.Intersect(Whole);
        if (area.IsEmpty || area.Width < 1 || area.Height < 1) return;
        var image = ScreenShot.Crop(_image, new Int32Rect((int)area.X, (int)area.Y, (int)area.Width, (int)area.Height));
        var (taken, text) = (_taken, _text);
        Finish();
        taken?.Invoke(image, _screen.HMonitor, text);
    }

    // ---------- Disegno ----------

    private void Draw(DrawingContext dc)
    {
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip, unit = dpi;
        var accent = (Brush)FindResource("AccentBrush");
        dc.PushTransform(new ScaleTransform(1 / dpi, 1 / dpi));
        dc.DrawImage(_image, Whole);

        // Non IsMouseOver: appena aperta resta falso finché il mouse non si muove
        bool mine = _pressed != null || NativeWindows.MonitorOfCursor() == _screen.HMonitor;
        var shade = new SolidColorBrush(Color.FromArgb((byte)(255 * Darkness), 0, 0, 0));
        if (!mine)
        {
            dc.DrawRectangle(shade, null, Whole);
            dc.Pop();
            return;
        }
        dc.DrawGeometry(shade, null, new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(Whole), new RectangleGeometry(_chosen)));
        double line = Math.Max(1, Math.Round(2 * unit));
        var outline = Rect.Inflate(_chosen, line / 2, line / 2);
        outline.Intersect(Rect.Inflate(Whole, -line / 2, -line / 2)); // a tutto schermo il contorno resta visibile
        dc.DrawRectangle(null, new Pen(accent, line), outline);

        // Le misure, sopra la zona o dentro se non c'è posto. Di un testo non contano
        var size = Text(_text ? Lang.T("Testo", "Text") : $"{_chosen.Width:0} × {_chosen.Height:0}", 12 * unit, (Brush)FindResource("OnAccentBrush"), bold: true);
        double width = size.Width + 14 * unit, height = size.Height + 6 * unit;
        double x = Math.Clamp(_chosen.Left, 0, Math.Max(0, Whole.Width - width)), y = _chosen.Top - height - 6 * unit;
        if (y < 0) (x, y) = (Math.Min(x + 8 * unit, Math.Max(0, Whole.Width - width)), _chosen.Top + 8 * unit);
        dc.DrawRoundedRectangle(accent, null, new Rect(x, y, width, height), 6 * unit, 6 * unit);
        dc.DrawText(size, new Point(x + 7 * unit, y + 3 * unit));

        if (!_dragging)
        {
            var hint = Text(_text
                ? Lang.T("Copia il testo: trascina una zona o clicca una finestra  ·  Invio: tutto lo schermo  ·  T: torna all'immagine  ·  Esc: annulla",
                    "Copy the text: drag an area or click a window  ·  Enter: whole screen  ·  T: back to the image  ·  Esc: cancel")
                : Lang.T("Trascina una zona o clicca una finestra  ·  Invio: tutto lo schermo  ·  T: copia il testo  ·  Esc: annulla",
                    "Drag an area or click a window  ·  Enter: whole screen  ·  T: copy the text  ·  Esc: cancel"), 13 * unit, (Brush)FindResource("TextBrush"));
            var box = new Rect((Whole.Width - hint.Width) / 2 - 18 * unit, Whole.Height - 70 * unit, hint.Width + 36 * unit, hint.Height + 18 * unit);
            dc.DrawRoundedRectangle((Brush)FindResource("SurfaceBrush"), null, box, 16 * unit, 16 * unit);
            dc.DrawText(hint, new Point(box.Left + 18 * unit, box.Top + 9 * unit));
        }
        dc.Pop();
    }

    private FormattedText Text(string text, double size, Brush brush, bool bold = false) => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
        new Typeface((FontFamily)FindResource("UiFont"), FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal), size, brush, 1);

    // ---------- Mouse e tastiera ----------

    /// <summary>Il pixel sotto il mouse, anche quando trascinando esce dallo schermo.</summary>
    private Point Position(MouseEventArgs e)
    {
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var point = e.GetPosition(this);
        return new Point(Math.Clamp(Math.Round(point.X * dpi), 0, Whole.Width), Math.Clamp(Math.Round(point.Y * dpi), 0, Whole.Height));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var point = Position(e);
        if (_pressed is not { } start) _chosen = Under(point);
        else
        {
            if (!_dragging && (point - start).Length < 5 * VisualTreeHelper.GetDpi(this).PixelsPerDip) return;
            _dragging = true;
            _chosen = new Rect(start, point);
        }
        _surface.InvalidateVisual();
    }

    protected override void OnMouseEnter(MouseEventArgs e) => _surface.InvalidateVisual();
    protected override void OnMouseLeave(MouseEventArgs e) => _surface.InvalidateVisual();

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        _pressed = Position(e);
        _chosen = Under(_pressed.Value);
        CaptureMouse();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_pressed == null) return;
        var area = _chosen;
        StopDragging();
        Accept(area);
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e) => Cancel();

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        if (_pressed != null) StopDragging();
    }

    private void StopDragging()
    {
        (_pressed, _dragging) = (null, false);
        ReleaseMouseCapture();
        _surface.InvalidateVisual();
    }

    /// <summary>Mentre si trascina si ricomincia da capo, altrimenti si chiude.</summary>
    private void Cancel()
    {
        if (_dragging) StopDragging();
        else Finish();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Cancel();
        else if (e.Key == Key.T && !e.IsRepeat)
        {
            _text = !_text;
            foreach (var window in _open) window._surface.InvalidateVisual();
        }
        else if (e.Key == Key.Enter && !e.IsRepeat)
        {
            // Lo schermo dove si trova il mouse, che può essere un altro
            IntPtr monitor = NativeWindows.MonitorOfCursor();
            var window = _open.FirstOrDefault(w => w._screen.HMonitor == monitor) ?? this;
            window.Accept(window.Whole);
        }
        else return;
        e.Handled = true;
    }
}
