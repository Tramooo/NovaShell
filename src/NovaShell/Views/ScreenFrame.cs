using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using ManagedShell;
using ManagedShell.AppBar;
using NovaShell.Services;
using NovaShell.Tiling;

namespace NovaShell.Views;

/// <summary>
/// La cornice intorno allo schermo: la barra a sinistra, tre bordi sottili che riservano spazio
/// (così le finestre massimizzate restano dentro) e quattro raccordi che arrotondano gli angoli.
/// Finestre piccole invece di una trasparente a tutto schermo: consuma molto meno.
/// </summary>
public sealed class ScreenFrame
{
    public static double Thickness => Config.Current.FrameThickness;
    public static double CornerRadius => Config.Current.CornerRadius;

    private readonly SideBar _bar;
    private readonly EdgeStrip _top, _right, _bottom;
    private readonly CornerWindow[] _corners;
    private readonly DesktopClock _clock;
    private bool _layoutPending;

    /// <summary>Il mouse si è fermato nella parte centrale di un bordo.</summary>
    public event Action<AppBarEdge>? EdgeHovered;

    /// <summary>I bordi hanno preso o cambiato posto.</summary>
    public event Action? LayoutChanged;

    public void AttachWorkspaces(WindowManager manager, ScreenSpace space) => _bar.AttachWorkspaces(manager, space);

    public void AttachDrawers(Drawers drawers) => _bar.Drawers = drawers;

    public AppBarScreen Screen { get; }

    public void ShowUnseen(bool unseen) => _bar.ShowUnseen(unseen);

    public double Scale => VisualTreeHelper.GetDpi(_bar).DpiScaleX;

    /// <summary>
    /// Area dentro la cornice, in pixel. Usa la posizione reale dei bordi:
    /// accanto a explorer la sua taskbar può spostarli.
    /// </summary>
    public WindowTools.PixelRect InnerBounds => new()
    {
        Left = WindowTools.RectOf(_bar).Right,
        Top = WindowTools.RectOf(_top).Bottom,
        Right = WindowTools.RectOf(_right).Left,
        Bottom = WindowTools.RectOf(_bottom).Top,
    };

    public ScreenFrame(ShellManager shell, AppBarScreen screen, SystemStatus status)
    {
        Screen = screen;
        _bar = new SideBar(shell, screen, status);
        _top = new EdgeStrip(shell, screen, AppBarEdge.Top);
        _right = new EdgeStrip(shell, screen, AppBarEdge.Right);
        _bottom = new EdgeStrip(shell, screen, AppBarEdge.Bottom);
        _corners = [new CornerWindow(0), new CornerWindow(90), new CornerWindow(180), new CornerWindow(270)];

        _clock = new DesktopClock(this);

        foreach (Window edge in new Window[] { _bar, _top, _right, _bottom })
        {
            edge.LocationChanged += (_, _) => QueueLayout();
            edge.SizeChanged += (_, _) => QueueLayout();
        }
        foreach (var edge in new[] { _top, _right, _bottom })
            edge.Hovered += side => EdgeHovered?.Invoke(side);
        _top.FullScreenChanged += fullScreen =>
        {
            foreach (var corner in _corners)
                corner.Visibility = fullScreen ? Visibility.Hidden : Visibility.Visible;
            if (!fullScreen) QueueLayout();
        };
    }

    public void Show()
    {
        _bar.Show();
        _top.Show();
        _right.Show();
        _bottom.Show();
        foreach (var corner in _corners) corner.Show();
        QueueLayout();
    }

    /// <summary>Rimette barra e bordi al loro posto, se qualcosa li ha spostati.</summary>
    public void Realign()
    {
        foreach (var edge in new AppBarWindow[] { _bar, _top, _right, _bottom }) edge.UpdatePosition();
        QueueLayout();
    }

    public void Close()
    {
        _clock.Close();
        foreach (var corner in _corners) corner.Close();
        foreach (AppBarWindow edge in new AppBarWindow[] { _top, _right, _bottom, _bar })
        {
            edge.AllowClose = true;
            edge.Close();
        }
    }

    private void QueueLayout()
    {
        if (_layoutPending) return;
        _layoutPending = true;
        _bar.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            _layoutPending = false;
            if (!_bar.IsLoaded) return;
            PlaceCorners();
            _clock.Apply();
            LayoutChanged?.Invoke();
        });
    }

    private void PlaceCorners()
    {
        var inner = InnerBounds;
        int size = (int)Math.Ceiling(CornerRadius * Scale);

        _corners[0].MoveTo(inner.Left, inner.Top, size);
        _corners[1].MoveTo(inner.Right - size, inner.Top, size);
        _corners[2].MoveTo(inner.Right - size, inner.Bottom - size, size);
        _corners[3].MoveTo(inner.Left, inner.Bottom - size, size);
    }
}

/// <summary>Un bordo sottile della cornice.</summary>
public sealed class EdgeStrip : AppBarWindow
{
    public event Action<bool>? FullScreenChanged;
    public event Action<AppBarEdge>? Hovered;

    private readonly DispatcherTimer _hoverTimer;
    private int _hoverTicks;

    public EdgeStrip(ShellManager shell, AppBarScreen screen, AppBarEdge edge)
        : base(shell.AppBarManager, shell.ExplorerHelper, shell.FullScreenHelper,
               screen, edge, AppBarMode.Normal, ScreenFrame.Thickness)
    {
        Title = "NovaShell Bordo";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        SetResourceReference(BackgroundProperty, "SurfaceBrush");

        // Una breve attesa, per non scattare quando il mouse è solo di passaggio
        _hoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        _hoverTimer.Tick += (_, _) => CheckHover(edge is AppBarEdge.Top or AppBarEdge.Bottom, edge);
        MouseEnter += (_, _) =>
        {
            _hoverTicks = 0;
            _hoverTimer.Start();
        };
        MouseLeave += (_, _) => _hoverTimer.Stop();
    }

    private void CheckHover(bool horizontal, AppBarEdge edge)
    {
        if (Services.WinMouseService.IsPressed)
        {
            // Arrivato qui trascinando un workspace: non si apre nulla, nemmeno lasciando il tasto, finché il mouse non esce e rientra
            _hoverTimer.Stop();
            return;
        }
        var mouse = Mouse.GetPosition(this);
        double along = horizontal ? mouse.X / ActualWidth : mouse.Y / ActualHeight;
        bool pressed = Mouse.LeftButton == MouseButtonState.Pressed; // per esempio trascinando una finestra
        _hoverTicks = along is > 0.25 and < 0.75 && !pressed ? _hoverTicks + 1 : 0;
        if (_hoverTicks == 2) Hovered?.Invoke(edge);
    }

    /// <summary>
    /// Lo schermo resta quello con cui è nata: se cambia davvero, App rifà la cornice. ManagedShell invece rilegge il principale subito,
    /// e mentre un gioco prende il controllo del monitor riceve uno schermo finto, grande quanto tutti insieme.
    /// </summary>
    protected override void SetScreenProperties(ScreenSetupReason reason) => UpdatePosition();

    protected override void OnSourceInitialized(object sender, EventArgs e)
    {
        // Con la GPU il primo disegno di finestre così sottili a volte si perde e il bordo resta invisibile.
        // Sono un colore pieno e fermo: il disegno software è affidabile e non costa nulla.
        HwndSource.FromHwnd(WindowTools.HandleOf(this))!.CompositionTarget!.RenderMode = RenderMode.SoftwareOnly;
        base.OnSourceInitialized(sender, e);
        WindowTools.MakeDecorative(this, clickThrough: false);
    }

    protected override void OnFullScreenEnter(FullScreenApp app)
    {
        base.OnFullScreenEnter(app);
        FullScreenChanged?.Invoke(true);
    }

    protected override void OnFullScreenLeave()
    {
        base.OnFullScreenLeave();
        FullScreenChanged?.Invoke(false);
    }
}

/// <summary>Raccordo concavo tra due bordi. I clic lo attraversano.</summary>
public sealed class CornerWindow : Window
{
    public CornerWindow(double rotation)
    {
        Title = "NovaShell Angolo";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        IsHitTestVisible = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        // Finché non ha un posto sta fuori dallo schermo: con la misura predefinita all'avvio si vedrebbe enorme
        (Left, Top, Width, Height) = (-32000, -32000, ScreenFrame.CornerRadius, ScreenFrame.CornerRadius);

        // Quadrato meno un quarto di cerchio, ruotato per ciascun angolo
        var shape = new Path
        {
            Data = Geometry.Parse("M0,0 L1,0 A1,1 0 0 0 0,1 Z"),
            Stretch = Stretch.Fill,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new RotateTransform(rotation),
        };
        shape.SetResourceReference(Shape.FillProperty, "SurfaceBrush");
        Content = shape;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        WindowTools.MakeDecorative(this, clickThrough: true);
    }

    public void MoveTo(int x, int y, int size) =>
        WindowTools.Place(this, WindowTools.Topmost, x, y, size, size);
}
