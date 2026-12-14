using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NovaShell.Services;
using NovaShell.Tiling;
using static NovaShell.Tiling.WindowStage;

namespace NovaShell.Views;

/// <summary>
/// La panoramica dei workspace: a sinistra tutti in colonna, accanto quello scelto in grande.
/// Le finestre sono copie in diretta disegnate da Windows sopra a questa: qui sotto restano sfondo, numeri e icone.
/// Le misure sono in pixel dello schermo, con l'origine nell'angolo della finestra.
/// </summary>
internal sealed class OverviewWindow : Window
{
    /// <summary>Una finestra in un riquadro. Quelle del workspace scelto compaiono due volte, anche in grande.</summary>
    private sealed class Tile
    {
        public required ManagedWindow Window;
        public bool Big;
        public Rect At, Goal; // dove si vede e dove sta andando
        public IntPtr Thumbnail;
        public bool IsLive; // la copia si vede
        public long Order; // quando si è registrata: le ultime stanno davanti
    }

    private sealed record Cell(int Workspace, Rect Bounds);

    private sealed class Surface(Action<DrawingContext> draw) : FrameworkElement
    {
        protected override void OnRender(DrawingContext dc) => draw(dc);
    }

    private readonly WindowManager _manager;
    private readonly Surface _surface;
    private readonly List<Tile> _tiles = new();
    private readonly Dictionary<IntPtr, ImageSource?> _icons = new();
    private readonly DispatcherTimer _refresh, _hiding;
    private EventHandler? _whenHidden;
    private List<Cell> _cells = new();
    private Rect _big;
    private ScreenSpace? _screen;
    private int _selected;
    private ManagedWindow? _chosen; // quella che si attiva con Invio
    private Action? _arrived; // sta tornando a grandezza naturale
    private long _leaveBy;
    private TimeSpan _lastFrame;
    private bool _moving;
    private long _registered;
    private int _opened; // le aperture annullate non devono più chiamare

    private Point _mouse, _pressedAt;
    private Tile? _pressed;
    private Cell? _pressedCell;
    private bool _dragging, _mouseDown;

    public IntPtr Handle { get; }

    public OverviewWindow(WindowManager manager)
    {
        _manager = manager;
        Title = "NovaShell Panoramica";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        SetResourceReference(BackgroundProperty, "SurfaceBrush");
        Content = _surface = new Surface(Draw);
        Handle = WindowTools.HandleOf(this);
        WindowTools.HideFromAltTab(this);

        // Le finestre cambiano da sole: si ridimensionano, si chiudono, compaiono in ritardo
        _refresh = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _refresh.Tick += (_, _) => Update();
        _hiding = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
    }

    private static double Motion => Config.Current.AnimateWindows ? Config.Current.AnimationScale : 0;

    // ---------- Apertura e chiusura ----------

    /// <param name="covered">Chiamata quando la panoramica è disegnata e copre lo schermo.</param>
    public void Open(ScreenSpace screen, Action covered)
    {
        Conceal();
        int opening = _opened;
        _screen = screen;
        _selected = screen.Current;
        _chosen = screen.LastFocused[_selected];
        var inner = screen.Inner;
        WindowTools.Cloak(Handle, true); // finché non è disegnata si vedrebbe bianca
        // Sempre davanti: sotto stanno per ricomparire le finestre degli altri workspace
        WindowTools.Place(this, WindowTools.Topmost, inner.Left, inner.Top, inner.Width, inner.Height);
        Show();
        // Di nuovo: passando a uno schermo con un altro ingrandimento WPF cambia la misura
        WindowTools.Place(this, WindowTools.Topmost, inner.Left, inner.Top, inner.Width, inner.Height);
        Update(natural: true);
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
        {
            if (opening != _opened) return;
            NativeWindows.Focus(Handle);
            WindowTools.Cloak(Handle, false);
            covered();
            _refresh.Start();
            Update();
        });
    }

    /// <summary>Le finestre del workspace tornano a grandezza naturale, poi si chiude.</summary>
    public void Leave(int workspace, Action arrived)
    {
        StopDragging();
        _selected = workspace;
        _arrived = arrived;
        _leaveBy = Environment.TickCount64 + (long)(450 * Motion);
        Update();
        StartMoving();
    }

    /// <summary>Sparisce subito o, se ci sono finestre che si stanno nascondendo, appena non si vedono più.</summary>
    public void Conceal(IReadOnlyList<IntPtr>? hiding = null)
    {
        _opened++;
        _refresh.Stop();
        _hiding.Stop();
        StopDragging();
        StopMoving();
        _arrived = null;
        if (hiding == null || !hiding.Any(NativeWindows.IsWindowVisible))
        {
            Clear();
            return;
        }
        long limit = Environment.TickCount64 + 300;
        _hiding.Tick -= _whenHidden;
        _whenHidden = (_, _) =>
        {
            if (Environment.TickCount64 < limit && hiding.Any(NativeWindows.IsWindowVisible)) return;
            _hiding.Stop();
            Clear();
        };
        _hiding.Tick += _whenHidden;
        _hiding.Start();
    }

    private void Clear()
    {
        Hide();
        foreach (var tile in _tiles) Unregister(tile);
        _tiles.Clear();
        _icons.Clear();
        _screen = null;
        _chosen = null;
    }

    // ---------- Disposizione ----------

    /// <param name="natural">Si sta aprendo: le finestre in uso partono da dove sono davvero.</param>
    private void Update(bool natural = false)
    {
        if (_screen is not { } screen) return;
        MeasureCells(screen);

        var before = _tiles.ToList();
        _tiles.Clear();
        var depth = NativeWindows.All().Select((h, i) => (h, i)).ToDictionary(x => x.h, x => x.i);
        foreach (var cell in _cells.Append(new Cell(_selected, _big)))
        {
            bool big = cell.Bounds == _big;
            foreach (var window in _manager.WindowsOn(screen, cell.Workspace).Where(w => !w.IsMinimized)
                         .OrderByDescending(w => depth.GetValueOrDefault(w.Handle, int.MaxValue))) // le più vicine per ultime, sopra alle altre
            {
                var place = WindowManager.PlaceOf(window);
                var small = Scaled(place, WindowManager.SpaceOf(screen, cell.Workspace), cell.Bounds);
                var real = new Rect(place.Left - screen.Inner.Left, place.Top - screen.Inner.Top, Math.Max(0, place.Width), Math.Max(0, place.Height));
                var tile = before.FirstOrDefault(t => t.Window == window && t.Big == big);
                if (tile != null) before.Remove(tile);
                else
                {
                    // In grande esce dalla sua miniatura
                    var twin = big ? _tiles.FirstOrDefault(t => t.Window == window) : null;
                    tile = new Tile { Window = window, Big = big, At = big && natural ? real : twin?.At ?? small };
                }
                tile.Goal = big && _arrived != null ? real : small;
                _tiles.Add(tile);
            }
        }
        foreach (var gone in before)
        {
            Unregister(gone);
            if (gone == _pressed) StopDragging();
        }
        if (_chosen == null || _chosen.Workspace != _selected || _chosen.IsMinimized || !_tiles.Any(t => t.Window == _chosen))
            _chosen = screen.LastFocused[_selected] is { IsMinimized: false } last ? last : _tiles.FirstOrDefault(t => t.Big)?.Window;

        if (_tiles.Any(t => (t != _pressed || !_dragging) && t.At != t.Goal)) StartMoving();
        Render();
    }

    private void MeasureCells(ScreenSpace screen)
    {
        double width = screen.Inner.Width, height = screen.Inner.Height, unit = screen.Scale;
        int count = 5; // come nella barra
        for (int i = count; i < WindowManager.WorkspaceCount; i++)
            if (i == screen.Current || i == _selected || screen.IsOccupied(i)) count = i + 1;

        double gap = 12 * unit, margin = 24 * unit, label = 26 * unit, ratio = width / height;
        double slot = (height - 2 * margin - count * gap) / (count + 1);
        double cellWidth = Math.Min(slot * ratio, width * 0.24), cellHeight = cellWidth / ratio;
        _cells = Enumerable.Range(0, count).Append(WindowManager.Aside)
            .Select((workspace, i) => new Cell(workspace, new Rect(margin + label, margin + i * (slot + gap) + (slot - cellHeight) / 2, cellWidth, cellHeight)))
            .ToList();

        double left = margin + label + cellWidth + 1.5 * margin, space = width - left - 1.5 * margin;
        double bigWidth = Math.Min(space, (height - 2 * margin) * ratio), bigHeight = bigWidth / ratio;
        _big = new Rect(left + (space - bigWidth) / 2, (height - bigHeight) / 2, bigWidth, bigHeight);
    }

    /// <summary>La posizione di una finestra dentro a una miniatura, tenendo le proporzioni.</summary>
    private static Rect Scaled(WindowTools.PixelRect window, WindowTools.PixelRect space, Rect cell)
    {
        double scale = Math.Min(cell.Width / space.Width, cell.Height / space.Height);
        double x = cell.Left + (cell.Width - space.Width * scale) / 2, y = cell.Top + (cell.Height - space.Height * scale) / 2;
        return new Rect(x + (window.Left - space.Left) * scale, y + (window.Top - space.Top) * scale,
            Math.Max(0, window.Width * scale), Math.Max(0, window.Height * scale));
    }

    // ---------- Movimento ----------

    private void StartMoving()
    {
        if (_moving) return;
        _moving = true;
        _lastFrame = TimeSpan.Zero;
        CompositionTarget.Rendering += Move;
    }

    private void StopMoving()
    {
        if (!_moving) return;
        _moving = false;
        CompositionTarget.Rendering -= Move;
    }

    /// <summary>A ogni fotogramma ogni finestra fa una parte della strada che le manca: così la meta può cambiare in corsa.</summary>
    private void Move(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == _lastFrame) return;
        double elapsed = _lastFrame == TimeSpan.Zero ? 16 : Math.Min(50, (now - _lastFrame).TotalMilliseconds);
        _lastFrame = now;
        double part = Motion > 0 ? 1 - Math.Exp(-elapsed / (50 * Motion)) : 1;
        bool arrived = true;
        double Step(double from, double to)
        {
            double next = from + (to - from) * part;
            if (Math.Abs(to - next) < 0.7) return to;
            arrived = false;
            return next;
        }
        foreach (var tile in _tiles)
        {
            if (tile == _pressed && _dragging) continue;
            tile.At = new Rect(Step(tile.At.X, tile.Goal.X), Step(tile.At.Y, tile.Goal.Y), Step(tile.At.Width, tile.Goal.Width), Step(tile.At.Height, tile.Goal.Height));
        }
        if (!arrived && _arrived != null && Environment.TickCount64 > _leaveBy) arrived = true;
        Render();
        if (!arrived) return;
        StopMoving();
        _surface.InvalidateVisual(); // ora che è ferma torna il contorno
        var done = _arrived;
        _arrived = null;
        done?.Invoke();
    }

    // ---------- Disegno ----------

    private void Render()
    {
        foreach (var tile in _tiles) DrawCopy(tile);
        long last = 0;
        foreach (var tile in _tiles.Where(t => t.Thumbnail != IntPtr.Zero).OrderBy(t => t == _pressed && _dragging).ToList())
        {
            if (tile.Order < last) Raise(tile);
            last = tile.Order;
        }
        _surface.InvalidateVisual();
    }

    /// <summary>La copia in diretta. Finché la finestra non è ricomparsa resta l'icona che c'è sotto.</summary>
    private void DrawCopy(Tile tile)
    {
        IntPtr h = tile.Window.Handle;
        if (tile.Thumbnail == IntPtr.Zero)
        {
            if (DwmRegisterThumbnail(Handle, h, out tile.Thumbnail) != 0)
            {
                (tile.Thumbnail, tile.IsLive) = (IntPtr.Zero, false);
                return;
            }
            tile.Order = ++_registered;
        }
        var (full, seen) = (NativeWindows.FullRect(h), NativeWindows.VisibleRect(h));
        int left = Math.Max(0, seen.Left - full.Left), top = Math.Max(0, seen.Top - full.Top);
        bool visible = NativeWindows.IsWindowVisible(h) && !NativeWindows.IsIconic(h) && !NativeWindows.IsProtected(h)
                       && seen.Width > 0 && seen.Height > 0 && tile.At.Width >= 1 && tile.At.Height >= 1
                       && (_arrived == null || tile.Big);
        var properties = new ThumbnailProperties
        {
            Flags = TNP_RECTDESTINATION | TNP_RECTSOURCE | TNP_OPACITY | TNP_VISIBLE,
            Opacity = (byte)Math.Round(255 * NativeWindows.OpacityOf(h)),
            Destination = Pixels(tile.At),
            Source = new WindowTools.PixelRect { Left = left, Top = top, Right = left + seen.Width, Bottom = top + seen.Height },
            Visible = visible ? 1 : 0,
        };
        tile.IsLive = DwmUpdateThumbnailProperties(tile.Thumbnail, ref properties) == 0 && visible;
    }

    private static WindowTools.PixelRect Pixels(Rect r) => new()
    {
        Left = (int)Math.Round(r.Left), Top = (int)Math.Round(r.Top), Right = (int)Math.Round(r.Right), Bottom = (int)Math.Round(r.Bottom),
    };

    private static void Unregister(Tile tile)
    {
        if (tile.Thumbnail != IntPtr.Zero) DwmUnregisterThumbnail(tile.Thumbnail);
        tile.Thumbnail = IntPtr.Zero;
    }

    private void Draw(DrawingContext dc)
    {
        if (_screen is not { } screen) return;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip, unit = screen.Scale;
        Brush Get(string name) => (Brush)FindResource(name);
        var (container, high, accent, subtle) = (Get("ContainerBrush"), Get("ContainerHighBrush"), Get("AccentBrush"), Get("SubtleTextBrush"));
        dc.PushTransform(new ScaleTransform(1 / dpi, 1 / dpi));

        if (_arrived == null) // tornando a grandezza naturale restano solo le finestre
        {
            var ui = new Typeface((FontFamily)FindResource("UiFont"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            var icons = new Typeface((FontFamily)FindResource("IconFont"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            var target = _dragging ? CellAt(_mouse) : null;
            if (target?.Workspace == _pressed?.Window.Workspace) target = null; // è già lì
            double pad = 5 * unit;

            dc.DrawRoundedRectangle(container, target?.Bounds == _big ? new Pen(accent, 2 * unit) : null, Grown(_big, pad), 14 * unit, 14 * unit);
            foreach (var cell in _cells)
            {
                bool selected = cell.Workspace == _selected, over = cell == target;
                var outline = over ? new Pen(accent, 2.5 * unit) { DashStyle = DashStyles.Dash } : selected ? new Pen(accent, 2.5 * unit) : null;
                dc.DrawRoundedRectangle(over ? high : container, outline, Grown(cell.Bounds, pad), 10 * unit, 10 * unit);
                bool aside = cell.Workspace == WindowManager.Aside;
                var text = new FormattedText(aside ? "" : (cell.Workspace + 1).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, aside ? icons : ui, 14 * unit, selected ? accent : subtle, 1);
                dc.DrawText(text, new Point(cell.Bounds.Left - 20 * unit - text.Width / 2, cell.Bounds.Top + (cell.Bounds.Height - text.Height) / 2));
            }
        }

        foreach (var tile in _tiles.Where(t => _arrived == null || t.Big))
        {
            if (tile.At.Width < 1 || tile.At.Height < 1) continue;
            if (tile.Big && tile.Window == _chosen && _arrived == null && !_dragging && !_moving)
                dc.DrawRoundedRectangle(null, new Pen(accent, 2.5 * unit), Grown(tile.At, 2.5 * unit), 8 * unit, 8 * unit);
            if (tile.IsLive) continue; // la copia arriva sullo schermo un attimo prima: muovendosi questo sporgerebbe
            dc.DrawRectangle(high, null, tile.At);
            double size = Math.Min((tile.Big ? 48 : 24) * unit, Math.Min(tile.At.Width, tile.At.Height) * 0.6);
            if (IconOf(tile.Window) is { } icon)
                dc.DrawImage(icon, new Rect(tile.At.Left + (tile.At.Width - size) / 2, tile.At.Top + (tile.At.Height - size) / 2, size, size));
        }
        dc.Pop();
    }

    private static Rect Grown(Rect r, double by) => new(r.Left - by, r.Top - by, r.Width + 2 * by, r.Height + 2 * by);

    private ImageSource? IconOf(ManagedWindow window)
    {
        if (!_icons.TryGetValue(window.Handle, out var icon)) _icons[window.Handle] = icon = LauncherView.IconOf(_manager.Describe(window));
        return icon;
    }

    // ---------- Tastiera ----------

    private void Select(int workspace)
    {
        if (workspace == _selected) return;
        _selected = workspace;
        _chosen = null;
        Update();
    }

    private void Step(int step)
    {
        int index = _cells.FindIndex(c => c.Workspace == _selected);
        Select(_cells[Math.Clamp(index + step, 0, _cells.Count - 1)].Workspace);
    }

    /// <summary>La finestra dopo, in ordine da sinistra e poi dall'alto.</summary>
    private void Choose(int step)
    {
        var windows = _tiles.Where(t => t.Big).OrderBy(t => t.Goal.Left).ThenBy(t => t.Goal.Top).Select(t => t.Window).ToList();
        if (windows.Count == 0) return;
        _chosen = windows[Math.Clamp(windows.IndexOf(_chosen!) + step, 0, windows.Count - 1)];
        Render();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (_screen == null || _arrived != null) return;
        e.Handled = true;
        switch (e.Key)
        {
            case Key.Escape when _dragging:
                StopDragging();
                Update();
                break;
            case Key.Escape: _manager.LeaveOverview(); break;
            case Key.Enter: _manager.LeaveOverview(_selected, _chosen); break;
            case Key.Up: Step(-1); break;
            case Key.Down: Step(+1); break;
            case Key.Left: Choose(-1); break;
            case Key.Right: Choose(+1); break;
            case >= Key.D1 and <= Key.D9: _manager.LeaveOverview(e.Key - Key.D1); break;
            case >= Key.NumPad1 and <= Key.NumPad9: _manager.LeaveOverview(e.Key - Key.NumPad1); break;
            default: e.Handled = false; break;
        }
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        // Alt+F4 chiude la panoramica, non la distrugge
        if (!_manager.IsClosing)
        {
            e.Cancel = true;
            _manager.LeaveOverview();
        }
        base.OnClosing(e);
    }

    // ---------- Mouse ----------

    private Point Position(MouseEventArgs e)
    {
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var point = e.GetPosition(this);
        return new Point(point.X * dpi, point.Y * dpi);
    }

    private Cell? CellAt(Point point) =>
        _cells.FirstOrDefault(c => c.Bounds.Contains(point)) ?? (_big.Contains(point) ? new Cell(_selected, _big) : null);

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (_arrived == null && !_dragging && _cells.Count > 0) Step(-Math.Sign(e.Delta));
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (_arrived != null) return;
        _mouse = _pressedAt = Position(e);
        _mouseDown = true;
        _pressedCell = CellAt(_mouse);
        _pressed = _tiles.LastOrDefault(t => t.At.Contains(_mouse));
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_arrived != null || _screen is not { } screen) return;
        _mouse = Position(e);
        Cursor = _dragging ? Cursors.SizeAll : CellAt(_mouse) != null ? Cursors.Hand : Cursors.Arrow;
        if (!_mouseDown || _pressed is not { } tile) return;
        if (!_dragging)
        {
            if ((_mouse - _pressedAt).Length < 6 * screen.Scale) return;
            _dragging = true;
        }
        // Rimpicciolita sotto il mouse, così si vede dove la si lascia
        double shrink = Math.Min(1, 240 * screen.Scale / Math.Max(1, Math.Max(tile.Goal.Width, tile.Goal.Height)));
        double width = tile.Goal.Width * shrink, height = tile.Goal.Height * shrink;
        tile.At = new Rect(_mouse.X - width / 2, _mouse.Y - height / 2, width, height);
        Render();
    }

    /// <summary>Le copie si sovrappongono nell'ordine in cui si registrano: rifatta per ultima sta davanti.</summary>
    private void Raise(Tile tile)
    {
        IntPtr before = tile.Thumbnail;
        tile.Thumbnail = IntPtr.Zero;
        DrawCopy(tile);
        if (before != IntPtr.Zero) DwmUnregisterThumbnail(before);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!_mouseDown || _arrived != null) return;
        _mouse = Position(e);
        var (tile, cell, from, dragged) = (_pressed, CellAt(_mouse), _pressedCell, _dragging);
        StopDragging();
        if (dragged)
        {
            if (tile != null && cell != null && cell.Workspace != tile.Window.Workspace)
            {
                var (window, at) = (tile.Window, tile.At);
                _manager.MoveInOverview(window, cell.Workspace);
                Update();
                foreach (var moved in _tiles.Where(t => t.Window == window)) moved.At = at; // parte da dove è stata lasciata
                StartMoving();
            }
            Update();
            return;
        }
        if (cell?.Workspace != from?.Workspace) return;
        if (cell == null) _manager.LeaveOverview();
        else _manager.LeaveOverview(cell.Workspace, tile?.Window);
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        if (!_mouseDown) return;
        StopDragging();
        Update();
    }

    private void StopDragging()
    {
        (_mouseDown, _dragging, _pressed, _pressedCell) = (false, false, null, null);
        ReleaseMouseCapture();
    }
}
