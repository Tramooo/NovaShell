using ManagedShell.AppBar;
using NovaShell.Services;
using NovaShell.Tiling;

namespace NovaShell.Views;

/// <summary>Tutti i pannelli di uno schermo e i bordi da cui escono. Ne resta aperto uno alla volta.</summary>
public sealed class Drawers
{
    private readonly Drawer _launcher, _dashboard, _levels, _session, _quick, _banner, _popout;
    private readonly PopoutView _popoutView;
    private readonly QuickView _quickView;
    private readonly LevelsView _levelsView;

    public Drawers(ScreenFrame frame, NotificationService notifications, SystemStatus status)
    {
        var levels = _levelsView = new LevelsView(frame.Screen);
        _launcher = new Drawer(frame, AppBarEdge.Bottom, new LauncherView(), length: 560, depth: 470);
        _dashboard = new Drawer(frame, AppBarEdge.Top, new DashboardView(), DashboardView.Length, DashboardView.Depth);
        _levels = new Drawer(frame, AppBarEdge.Right, levels, LevelsView.Length, LevelsView.DepthOne);
        _session = new Drawer(frame, AppBarEdge.Left, new SessionView(), SessionView.Length, SessionView.Depth, DrawerAlign.End);

        _quickView = new QuickView(notifications);
        _quick = new Drawer(frame, AppBarEdge.Right, _quickView, QuickView.Length, QuickView.Depth);
        _popoutView = new PopoutView(status);
        _popout = new Drawer(frame, AppBarEdge.Left, _popoutView, length: 200, PopoutView.Depth);
        _popoutView.Resized += () => _popout.SetLength(_popoutView.NeededHeight);
        var banner = new BannerView(notifications);
        _banner = new Drawer(frame, AppBarEdge.Right, banner, BannerView.Length, BannerView.Depth, DrawerAlign.Start);
        _showBanner = item =>
        {
            // Niente avvisi sopra un film o un gioco, né mentre l'elenco è già davanti
            if (!Config.Current.Banners || _quick.IsOpen || NativeWindows.IsFullScreen(WindowTools.GetForegroundWindow())) return;
            banner.Show(item);
            _banner.OpenPassive();
        };
        _notifications = notifications;
        if (frame.Screen.Primary) notifications.Arrived += _showBanner; // un avviso solo, non uno per schermo

        levels.BrightnessFound += () => _levels.SetDepth(LevelsView.DepthTwo);
        frame.EdgeHovered += edge =>
        {
            if (edge == AppBarEdge.Top && Config.Current.HoverTop) OpenOnHover(_dashboard);
            else if (edge == AppBarEdge.Right && Config.Current.HoverRight) OpenOnHover(_levels);
        };
    }

    private readonly NotificationService _notifications;
    private readonly Action<NotificationItem> _showBanner;

    /// <summary>L'avviso non c'è: può stare insieme agli altri.</summary>
    private Drawer[] All => [_launcher, _dashboard, _levels, _session, _quick, _popout];

    public void ToggleLauncher() => Toggle(_launcher);
    public void ToggleDashboard() => Toggle(_dashboard);

    /// <summary>Il volume è appena cambiato dalla tastiera.</summary>
    public void ShowLevels()
    {
        _levelsView.RefreshVolume();
        if (All.All(d => d == _levels || !d.IsOpen)) _levels.OpenBriefly();
    }

    public void ToggleSession() => Toggle(_session);

    public void ToggleQuick()
    {
        _banner.CloseDrawer();
        Toggle(_quick);
    }

    /// <param name="anchor">Altezza sullo schermo dell'icona premuta.</param>
    public void TogglePopout(Popout kind, int anchor)
    {
        CloseOthers(_popout);
        bool same = _popoutView.Kind == kind;
        if (same && _popout.JustClosed) return;
        if (same && _popout.IsOpen)
        {
            _popout.CloseDrawer();
            return;
        }
        _popoutView.Show(kind);
        _popout.OpenAt(anchor, _popoutView.NeededHeight);
    }

    private void Toggle(Drawer drawer)
    {
        CloseOthers(drawer);
        drawer.Toggle();
    }

    private void OpenOnHover(Drawer drawer)
    {
        // Passare il mouse sul bordo non deve chiudere un pannello aperto apposta
        if (All.Any(d => d.IsOpen)) return;
        drawer.OpenOnHover();
    }

    private void CloseOthers(Drawer drawer)
    {
        foreach (var other in All)
            if (other != drawer) other.CloseDrawer();
    }

    public void Close()
    {
        _notifications.Arrived -= _showBanner;
        _quickView.Detach();
        foreach (var drawer in All.Append(_banner)) drawer.CloseForReal();
    }
}
