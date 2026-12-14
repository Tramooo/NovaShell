using NovaShell.Services;
using NovaShell.Views;
using static NovaShell.Tiling.NativeWindows;

namespace NovaShell.Tiling;

/// <summary>
/// La panoramica: tutti i workspace di uno schermo in miniatura, con le finestre da trascinare dall'uno all'altro.
/// Windows non disegna le copie delle finestre nascoste: finché la panoramica copre lo schermo, sotto si mostrano tutte.
/// </summary>
public sealed partial class WindowManager
{
    private ScreenSpace? _overview; // lo schermo su cui è aperta, quando lo copre già
    private OverviewWindow? _overviewWindow;
    private bool _opening, _leaving, _leavingToAside;

    /// <summary>Con la panoramica aperta la barra mostra comunque solo le finestre del workspace in uso.</summary>
    internal bool BelongsInBar(IntPtr h) =>
        _overview is not { } screen || !_windows.TryGetValue(h, out var window) || window.Screen != screen || window.Workspace == screen.Current;

    internal bool IsOverviewOpen(ScreenSpace screen) => _overview == screen;

    public void ToggleOverview()
    {
        if (_dragging) return;
        if (_overview != null || _opening) LeaveOverview();
        else OpenOverview(ActiveScreen);
    }

    private void OpenOverview(ScreenSpace screen)
    {
        if (_hooks.Count == 0 || !screen.IsReady) return;
        IntPtr foreground = WindowTools.GetForegroundWindow();
        if (MonitorOf(foreground) == screen.Monitor && IsFullScreen(foreground)) return; // un gioco o un film

        CloseAside(now: true);
        EndSlide(now: true);
        _animator.Finish();
        Activate(screen);
        _overviewWindow ??= new OverviewWindow(this);
        _opening = true;
        _overviewWindow.Open(screen, () => Uncover(screen));
    }

    /// <summary>Lo schermo è coperto: ora le finestre degli altri workspace si possono mostrare senza che si vedano.</summary>
    private void Uncover(ScreenSpace screen)
    {
        (_opening, _leaving, _overview) = (false, false, screen);
        foreach (var window in _windows.Values.Where(w => w.Workspace == Aside && w.Screen != screen).ToList()) Transfer(window, screen, Aside);
        for (int i = 0; i <= Aside; i++)
        {
            ArrangeTiles(screen, i);
            if (i == Aside) CenterLoose(screen);
            foreach (var window in On(screen, i).Where(w => !w.IsShown)) SetShown(window, true);
        }
        _shownAt = Environment.TickCount64;
        SaveHidden();
        Changed?.Invoke();
    }

    private void ArrangeTiles(ScreenSpace screen, int workspace)
    {
        if (IsTiling || workspace == Aside) Arrange(screen, workspace);
    }

    /// <summary>Le finestre a scomparsa senza un riquadro vanno al centro, come quando le si richiama.</summary>
    private void CenterLoose(ScreenSpace screen)
    {
        foreach (var window in On(screen, Aside).Where(w => !w.IsMinimized && screen.Trees[Aside].Find(w) == null)) Center(window);
    }

    /// <summary>Chiude la panoramica andando in un workspace, o restando in quello di prima.</summary>
    /// <param name="window">La finestra da attivare.</param>
    internal void LeaveOverview(int? workspace = null, ManagedWindow? window = null, bool now = false)
    {
        if (_opening)
        {
            _opening = false;
            _overviewWindow!.Conceal();
        }
        if (_overview is not { } screen) return;
        if (_leaving)
        {
            if (now) FinishOverview();
            return;
        }
        int target = workspace is { } wanted && (wanted != Aside || On(screen, Aside).Count > 0) ? wanted : screen.Current;
        if (window != null) screen.LastFocused[target] = window;
        _leaving = true;
        _leavingToAside = target == Aside;
        if (!_leavingToAside) screen.Current = target;
        Changed?.Invoke();
        if (now) FinishOverview();
        else _overviewWindow!.Leave(target, FinishOverview);
    }

    private void FinishOverview()
    {
        if (_overview is not { } screen) return;
        bool focus = WindowTools.GetForegroundWindow() == _overviewWindow!.Handle; // altrimenti si è già passati ad altro
        (_overview, _leaving) = (null, false);
        var hidden = HideOthers(screen, Enumerable.Range(0, Aside + 1).Where(w => w != Aside || !_leavingToAside));
        _overviewWindow.Conceal(hidden);
        _shownAt = Environment.TickCount64;
        if (_leavingToAside) OpenAside(screen);
        else if (focus) FocusCurrent(screen);
        else
        {
            UpdateBorder();
            Changed?.Invoke();
        }
        Arrange();
        _scanTimer.Start(); // quello che è successo intanto
    }

    /// <summary>Porta una finestra in un altro workspace senza seguirla.</summary>
    internal void MoveInOverview(ManagedWindow window, int workspace)
    {
        if (_overview is not { } screen || _leaving || window.Screen != screen || window.Workspace == workspace || !_windows.ContainsValue(window)) return;
        int from = window.Workspace;
        Transfer(window, screen, workspace);
        window.IsEntering = false;
        screen.LastFocused[workspace] = window;
        ArrangeTiles(screen, from);
        ArrangeTiles(screen, workspace);
        if (workspace == Aside) CenterLoose(screen);
        UpdateBorder();
        Changed?.Invoke();
    }

    internal IReadOnlyList<ManagedWindow> WindowsOn(ScreenSpace screen, int workspace) => On(screen, workspace);

    /// <summary>Lo spazio che la miniatura di un workspace rappresenta.</summary>
    internal static WindowTools.PixelRect SpaceOf(ScreenSpace screen, int workspace) => workspace == Aside ? AreaOf(screen, Aside) : screen.Inner;

    /// <summary>Dov'è la finestra, o dove sta per andare.</summary>
    internal static WindowTools.PixelRect PlaceOf(ManagedWindow window)
    {
        bool tiled = (IsTiling || window.Workspace == Aside) && window.Screen.Trees[window.Workspace].Find(window) != null;
        if (tiled && window.Target is { } target && !IsZoomed(window.Handle) && !IsFullScreen(window.Handle)) return target;
        return VisibleRect(window.Handle) is { Width: > 0 } seen ? seen : window.Screen.Area;
    }
}
