using System.Windows.Threading;
using NovaShell.Services;
using NovaShell.Views;
using static NovaShell.Tiling.NativeWindows;

namespace NovaShell.Tiling;

/// <summary>
/// Il workspace a scomparsa: le finestre messe da parte compaiono al centro dello schermo in uso, sopra quello che c'è.
/// Per il resto è un workspace come gli altri, il decimo: stesse scorciatoie per spostarsi, scambiare e ridimensionare.
/// </summary>
public sealed partial class WindowManager
{
    internal const int Aside = WorkspaceCount;

    private ScreenSpace? _aside; // lo schermo su cui è aperto
    private DimWindow? _dim;

    /// <summary>C'è almeno una finestra messa da parte.</summary>
    public bool HasAside => _windows.Values.Any(w => w.Workspace == Aside);

    internal bool IsAsideOpen(ScreenSpace screen) => _aside == screen;

    private bool IsHere(ScreenSpace screen, int workspace) => workspace == screen.Current || workspace == screen.Front || screen == _overview;

    /// <summary>Lo spazio a disposizione di un workspace: quello a scomparsa sta al centro, più largo se le finestre sono tante.</summary>
    /// <param name="entering">Finestra che sta per entrare: se non si contasse anche lei, le due potrebbero non starci affiancate e finirebbero in pila.</param>
    private static WindowTools.PixelRect AreaOf(ScreenSpace screen, int workspace, ManagedWindow? entering = null)
    {
        var area = screen.Area;
        if (workspace != Aside) return area;
        int count = screen.Trees[Aside].VisibleLeaves.Count();
        if (entering is { IsMinimized: false }) count++;
        bool wide = area.Width >= area.Height;
        double share = count <= 1 ? 0.45 : count == 2 ? 0.7 : 0.85;
        double least = (count <= 1 ? 1100 : 1700) * screen.Scale; // su uno schermo piccolo serve una parte più grande
        int Along(int size) => (int)Math.Min(size * 0.9, Math.Max(size * share, least));

        int width = wide ? Along(area.Width) : area.Width * 9 / 10, height = wide ? area.Height * 8 / 10 : (int)(area.Height * share);
        int x = area.Left + (area.Width - width) / 2, y = area.Top + (area.Height - height) / 2;
        return new WindowTools.PixelRect { Left = x, Top = y, Right = x + width, Bottom = y + height };
    }

    public void ToggleAside() => ToggleAside(ActiveScreen);

    public void ToggleAside(ScreenSpace screen)
    {
        if (_dragging) return;
        LeaveOverview(now: true);
        if (_aside != null) CloseAside(focus: true);
        else OpenAside(screen);
    }

    /// <summary>Mette da parte la finestra attiva, o la riporta nel workspace in uso se lo era già.</summary>
    public void SetAside()
    {
        if (_dragging || Active is not { } window) return;
        if (window.Workspace == Aside)
        {
            TakeBack(window);
            return;
        }
        if (IsFullScreen(window.Handle)) return;
        EndSlide(now: true);
        var screen = window.Screen;
        Transfer(window, _aside ?? screen, Aside);
        window.Screen.LastFocused[Aside] = window;
        SaveHidden();
        Arrange();
        FocusCurrent(screen);
    }

    private void TakeBack(ManagedWindow window)
    {
        var screen = window.Screen;
        Transfer(window, screen, screen.Current);
        window.IsEntering = false; // parte da dov'è
        screen.LastFocused[screen.Current] = window;
        CloseAside(now: true);
        Arrange();
        FocusCurrent(screen);
    }

    private void OpenAside(ScreenSpace screen)
    {
        var windows = _windows.Values.Where(w => w.Workspace == Aside).ToList();
        if (windows.Count == 0 || !screen.IsReady) return;
        LeaveOverview(now: true);
        CloseAside(now: true);
        EndSlide(now: true);
        _animator.Finish();
        foreach (var window in windows.Where(w => w.Screen != screen)) Transfer(window, screen, Aside);

        bool restored = windows.Any(w => w.IsMinimized);
        foreach (var window in windows) window.IsMinimized = false; // chiamandole le si vuole vedere
        _aside = screen;
        screen.LastFocused[Aside] ??= windows[0];

        if (_dim == null)
        {
            _dim = new DimWindow();
            _dim.Clicked += () => CloseAside(focus: true);
        }
        _dim.Open(screen.Inner, SlideTime);
        Arrange(screen, Aside); // prima di mostrarle, così appaiono già al loro posto
        foreach (var window in windows)
        {
            if (screen.Trees[Aside].Find(window) == null) Center(window);
            SetShown(window, true);
        }
        _shownAt = Environment.TickCount64;
        SaveHidden();
        FocusCurrent(screen);
        StackAside();
        if (!restored) return;

        // Chi era a icona accetta il suo posto solo dopo essere tornata
        var later = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        later.Tick += (_, _) =>
        {
            later.Stop();
            Arrange();
        };
        later.Start();
    }

    /// <param name="focus">Torna alla finestra del workspace, se quella attiva era qui.</param>
    private void CloseAside(bool now = false, bool focus = false)
    {
        if (_aside is not { } screen) return;
        focus &= Active is not { } active || active.Screen == screen;
        bool fade = !now && SlideScale > 0;
        _aside = null;
        foreach (var window in On(screen, Aside).Where(w => w.IsShown)) SetShown(window, false, fade);
        _dim?.Conceal(fade ? SlideTime : TimeSpan.Zero);
        SaveHidden();
        if (focus)
        {
            FocusCurrent(screen);
            return;
        }
        UpdateBorder();
        Changed?.Invoke();
    }

    /// <summary>Dall'alto: la finestra attiva, le altre messe da parte, l'ombra.</summary>
    private void StackAside()
    {
        if (_aside is not { } screen || _dim == null) return;
        IntPtr above = IntPtr.Zero;
        foreach (var window in On(screen, Aside).OrderBy(w => w != screen.LastFocused[Aside]))
        {
            PlaceBehind(window.Handle, above);
            above = window.Handle;
        }
        PlaceBehind(_dim.Handle, above);
    }

    /// <summary>Chiuse o ridotte a icona tutte le finestre messe da parte, non resta niente da mostrare.</summary>
    private void CloseEmptyAside()
    {
        if (_aside is { } screen && On(screen, Aside).All(w => w.IsMinimized)) CloseAside(focus: true);
    }
}
