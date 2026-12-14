using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ManagedShell.AppBar;
using NovaShell.Controls;
using NovaShell.Services;

namespace NovaShell.Views;

/// <summary>Contenuto di un pannello: viene avvisato di apertura e chiusura, così lavora solo quando si vede.</summary>
public interface IDrawerContent
{
    /// <summary>Il contenuto chiede di chiudere il pannello.</summary>
    event Action? CloseRequested;

    void OnOpened();
    void OnClosed();
}

public enum DrawerAlign { Start, Center, End }

/// <summary>Finestra trasparente appoggiata a un bordo della cornice, con un <see cref="DrawerPanel"/> dentro.</summary>
public sealed class Drawer : Window
{
    [StructLayout(LayoutKind.Sequential)]
    private struct CursorPoint { public int X, Y; }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out CursorPoint point);

    private readonly ScreenFrame _frame;
    private readonly AppBarEdge _edge;
    private readonly DrawerAlign _align;
    private double _length;
    private int? _anchor; // altezza sullo schermo a cui centrarsi, invece dell'allineamento
    private double _depth;
    private readonly DrawerPanel _panel;
    private readonly IDrawerContent _content;
    private readonly DispatcherTimer _hoverTimer;
    private int _ticksOutside;
    private bool _closing;
    private long _deactivatedAt;
    private IntPtr _previousWindow;

    public bool IsOpen { get; private set; }

    /// <summary>Non si chiude usando un'altra finestra.</summary>
    public bool Stays { get; init; }

    /// <param name="length">Dimensione lungo il bordo.</param>
    /// <param name="depth">Quanto sporge dal bordo.</param>
    public Drawer(ScreenFrame frame, AppBarEdge edge, FrameworkElement content, double length, double depth,
                  DrawerAlign align = DrawerAlign.Center)
    {
        _frame = frame;
        _edge = edge;
        _align = align;
        _length = length + 2 * DrawerPanel.Radius;
        _depth = depth + DrawerPanel.Slack;
        _content = (IDrawerContent)content;
        _content.CloseRequested += CloseDrawer;

        Title = "NovaShell Pannello";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        UseLayoutRounding = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        FontFamily = (FontFamily)FindResource("UiFont");
        SetResourceReference(ForegroundProperty, "TextBrush");

        _panel = new DrawerPanel(edge, content);
        Content = _panel;

        _hoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _hoverTimer.Tick += (_, _) => CloseIfMouseLeft();
        Deactivated += (_, _) =>
        {
            if (!IsOpen || Stays) return;
            _deactivatedAt = Environment.TickCount64;
            CloseDrawer();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            CloseDrawer();
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        WindowTools.HideFromAltTab(this);
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        // Alt+F4 chiude il pannello, non lo distrugge
        if (!_closing)
        {
            e.Cancel = true;
            CloseDrawer();
        }
        base.OnClosing(e);
    }

    public void CloseForReal()
    {
        _closing = true;
        CloseDrawer();
        Close();
    }

    public void SetDepth(double depth)
    {
        _depth = depth + DrawerPanel.Slack;
        if (IsOpen) Place();
    }

    /// <summary>Premere un pulsante della barra toglie il focus e chiude già il pannello: il clic non deve riaprirlo.</summary>
    public bool JustClosed => !IsOpen && Environment.TickCount64 - _deactivatedAt <= 500;

    /// <summary>Si apre, o si sposta se è già aperto, all'altezza di un punto dello schermo.</summary>
    public void OpenAt(int anchor, double length)
    {
        (_anchor, _length) = (anchor, length + 2 * DrawerPanel.Radius);
        if (IsOpen) Place();
        else
        {
            _panel.BeginAnimation(DrawerPanel.ProgressProperty, null); // esce da capo, accanto alla nuova icona
            Open();
        }
    }

    public void SetLength(double length)
    {
        _length = length + 2 * DrawerPanel.Radius;
        if (IsOpen) Place();
    }

    public void Toggle()
    {
        if (IsOpen) CloseDrawer();
        else if (!JustClosed) Open();
    }

    /// <summary>Apre e prende il focus; si chiude con Esc o cliccando altrove.</summary>
    public void Open()
    {
        _hoverTimer.Stop();
        _previousWindow = WindowTools.GetForegroundWindow();
        Reveal();
        Tiling.NativeWindows.Focus(WindowTools.HandleOf(this)); // Activate() non basta se la scorciatoia arriva da un'altra app
    }

    /// <summary>Apre senza togliere il focus alla finestra in uso; si chiude quando il mouse si allontana.</summary>
    public void OpenOnHover()
    {
        if (IsOpen) return;
        Reveal();
        _ticksOutside = 0;
        _hoverTimer.Start();
    }

    /// <summary>Apre senza togliere il focus e si chiude da solo, come un indicatore. Ogni chiamata lo tiene aperto ancora.</summary>
    public void OpenBriefly()
    {
        if (IsOpen && !_hoverTimer.IsEnabled) return; // aperto apposta: resta com'è
        Reveal();
        _ticksOutside = -12; // circa un secondo e mezzo, poi si chiude se il mouse non c'è sopra
        _hoverTimer.Start();
    }

    /// <summary>Apre senza togliere il focus; decide il contenuto quando chiudersi.</summary>
    public void OpenPassive() => Reveal();

    private void Reveal()
    {
        if (IsOpen) return;
        IsOpen = true;
        Place();
        Show();
        _content.OnOpened();
        Animate(1, 420, new BackEase { Amplitude = 0.22, EasingMode = EasingMode.EaseOut });
    }

    public void CloseDrawer()
    {
        if (!IsOpen) return;
        IsOpen = false;
        _hoverTimer.Stop();
        _content.OnClosed();
        if (_closing) return;
        // Chiuso senza passare a un'altra finestra (Esc, scorciatoia): torna a quella di prima
        if (IsActive && _previousWindow != IntPtr.Zero) WindowTools.SetForegroundWindow(_previousWindow);
        _previousWindow = IntPtr.Zero;
        Animate(0, 220, new CubicEase { EasingMode = EasingMode.EaseIn });
    }

    /// <summary>Sparisce subito, senza animazione.</summary>
    /// <returns>Vero se si vedeva.</returns>
    public bool Vanish()
    {
        if (!IsVisible) return false;
        CloseDrawer();
        _panel.BeginAnimation(DrawerPanel.ProgressProperty, null);
        Hide();
        return true;
    }

    private void Animate(double to, int milliseconds, IEasingFunction easing)
    {
        // Parte dal valore attuale, quindi si può invertire a metà senza scatti
        var animation = new DoubleAnimation(to, TimeSpan.FromMilliseconds(milliseconds * Config.Current.AnimationScale)) { EasingFunction = easing };
        if (to == 0)
        {
            animation.Completed += (_, _) =>
            {
                if (!IsOpen && !_closing) Hide();
            };
        }
        _panel.BeginAnimation(DrawerPanel.ProgressProperty, animation);
    }

    /// <summary>Appoggia la finestra al bordo interno della cornice, con un pixel di sovrapposizione.</summary>
    private void Place()
    {
        var inner = _frame.InnerBounds;
        double scale = _frame.Scale;
        bool horizontal = _edge is AppBarEdge.Top or AppBarEdge.Bottom;
        int available = horizontal ? inner.Width : inner.Height;
        int length = Math.Min((int)Math.Ceiling(_length * scale), available);
        int depth = (int)Math.Ceiling(_depth * scale);
        int start = _align switch
        {
            DrawerAlign.Start => 0,
            DrawerAlign.Center => (available - length) / 2,
            _ => available - length,
        };
        if (_anchor is { } anchor) start = Math.Clamp(anchor - inner.Top - length / 2, 0, available - length);

        var (x, y) = _edge switch
        {
            AppBarEdge.Top => (inner.Left + start, inner.Top - 1),
            AppBarEdge.Bottom => (inner.Left + start, inner.Bottom - depth + 1),
            AppBarEdge.Left => (inner.Left - 1, inner.Top + start),
            _ => (inner.Right - depth + 1, inner.Top + start),
        };
        WindowTools.Place(this, WindowTools.Topmost, x, y, horizontal ? length : depth, horizontal ? depth : length);
    }

    private void CloseIfMouseLeft()
    {
        // Margine: include lo spessore della cornice, da dove il mouse è partito
        int margin = (int)(ScreenFrame.Thickness * 1.5 * _frame.Scale);
        var rect = WindowTools.RectOf(this);
        bool inside = GetCursorPos(out var p)
                      && p.X >= rect.Left - margin && p.X <= rect.Right + margin
                      && p.Y >= rect.Top - margin && p.Y <= rect.Bottom + margin;

        _ticksOutside = (inside && _ticksOutside >= 0) || Mouse.LeftButton == MouseButtonState.Pressed ? 0 : _ticksOutside + 1;
        if (_ticksOutside >= 3) CloseDrawer();
    }
}
