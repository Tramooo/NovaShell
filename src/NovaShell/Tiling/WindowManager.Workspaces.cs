using NovaShell.Services;
using static NovaShell.Tiling.NativeWindows;

namespace NovaShell.Tiling;

// Il passaggio da un workspace all'altro, di colpo, scorrendo o trascinando con il mouse
public sealed partial class WindowManager
{
    public void SwitchTo(int workspace) => SwitchTo(ActiveScreen, workspace);

    /// <param name="carried">Finestra appena portata in quel workspace: resta in vista mentre le altre scorrono.</param>
    internal void SwitchTo(ScreenSpace screen, int workspace, ManagedWindow? carried = null)
    {
        if (workspace is < 0 or >= WorkspaceCount) return;
        if (_overview == screen && !_leaving)
        {
            LeaveOverview(workspace);
            return;
        }
        LeaveOverview(now: true);
        if (_aside == screen) CloseAside(now: workspace != screen.Current, focus: workspace == screen.Current);
        if (workspace == screen.Current) return;
        int previous = screen.Current, side = Math.Sign(workspace - previous);
        bool slides = BeginSlide(screen, carried);
        screen.Current = workspace;

        Arrange(); // prima di mostrarle, così appaiono già al loro posto
        var entering = Show(screen, workspace, carried);
        if (slides)
        {
            _slide!.Shown.Add(workspace);
            _slider.Enter(side, entering);
            _slider.Release(-side * screen.Inner.Height, SlideTime, Arrived(_slide));
        }
        else HideOthers(screen, [previous]);
        FocusCurrent(screen);
    }

    /// <summary>Mostra le finestre di un workspace e restituisce quelle da far entrare, dialoghi compresi.</summary>
    private List<IntPtr> Show(ScreenSpace screen, int workspace, ManagedWindow? except = null)
    {
        var entering = new List<IntPtr>();
        _shownAt = Environment.TickCount64;
        foreach (var window in On(screen, workspace))
        {
            // Non IsIconic: appena mostrate alcune (il Terminale) risultano ridotte a icona per un attimo
            if (window != except && !window.IsMinimized) entering.AddRange(window.HiddenDialogs.Append(window.Handle));
            SetShown(window, true);
        }
        return entering;
    }

    /// <summary>Nasconde le finestre di quei workspace, tranne quello in uso.</summary>
    private List<IntPtr> HideOthers(ScreenSpace screen, IEnumerable<int> workspaces)
    {
        var windows = workspaces.Where(w => w != screen.Current).SelectMany(w => On(screen, w)).Where(w => w.IsShown).ToList();
        HideAll(windows);
        SaveHidden();
        return windows.SelectMany(w => w.HiddenDialogs.Append(w.Handle)).ToList();
    }

    private List<ManagedWindow> On(ScreenSpace screen, int workspace) =>
        _windows.Values.Where(w => w.Screen == screen && w.Workspace == workspace).ToList();

    private void FocusCurrent(ScreenSpace screen)
    {
        Activate(screen);
        var target = screen.LastFocused[screen.Front] ?? screen.Tree.VisibleLeaves.FirstOrDefault()?.Window;
        Focus(target?.Handle ?? GetShellWindow());
        UpdateBorder();
        Changed?.Invoke();
    }

    /// <summary>Porta la finestra attiva in un altro workspace dello stesso schermo e la segue.</summary>
    public void SendTo(int workspace)
    {
        if (Active is { } window) SendTo(window, workspace);
    }

    private void SendTo(ManagedWindow window, int workspace)
    {
        if (workspace is < 0 or >= WorkspaceCount) return;
        if (window.Workspace == Aside) TakeBack(window);
        if (workspace == window.Screen.Current) return;
        EndSlide(now: true);
        var screen = window.Screen;
        var tree = screen.Tree;
        bool tiled = tree.Find(window) != null;
        tree.Remove(window);
        screen.LastFocused[screen.Current] = tree.VisibleLeaves.FirstOrDefault()?.Window;

        (window.Workspace, window.Home) = (workspace, null);
        if (tiled) InsertTile(window);
        screen.LastFocused[workspace] = window;
        SwitchTo(screen, workspace, window);
    }

    // ---------- Scorrimento fra workspace ----------

    /// <summary>Uno scorrimento in corso: finché dura si vedono le finestre di più workspace.</summary>
    private sealed class Slide
    {
        public required ScreenSpace Screen;
        public readonly HashSet<int> Shown = new();
    }

    private const double ElasticLimit = 90;

    private static double SlideScale => Config.Current.AnimateWindows ? Config.Current.AnimationScale : 0;
    private static TimeSpan SlideTime => TimeSpan.FromMilliseconds(280 * SlideScale);

    /// <summary>Copre le finestre dello schermo, pronte a scorrere. Falso se il cambio va fatto di colpo.</summary>
    private bool BeginSlide(ScreenSpace screen, ManagedWindow? carried = null)
    {
        EndSlide(now: true);
        _animator.Finish();
        if (SlideScale <= 0 || !screen.IsReady) return false;
        IntPtr foreground = WindowTools.GetForegroundWindow();
        if (MonitorOf(foreground) == screen.Monitor && IsFullScreen(foreground)) return false;

        var leaving = On(screen, screen.Current).Where(w => w != carried && !IsIconic(w.Handle)).ToList();
        if (leaving.Any(w => IsFullScreen(w.Handle))) return false;
        var dialogs = VisibleDialogs();
        if (!_slider.Begin(screen.Inner, leaving.SelectMany(w => dialogs[w.Handle].Append(w.Handle)), carried?.Handle ?? IntPtr.Zero)) return false;
        _slide = new Slide { Screen = screen };
        _slide.Shown.Add(screen.Current);
        return true;
    }

    private Action Arrived(Slide slide) => () =>
    {
        if (_slide == slide) EndSlide(now: false); // nel frattempo può esserne partito un altro
    };

    /// <param name="now">Falso per aspettare che le finestre di troppo siano sparite, prima di scoprire quelle vere.</param>
    private void EndSlide(bool now)
    {
        _swiped = null;
        if (_slide is not { } slide) return;
        _slide = null;
        var hidden = HideOthers(slide.Screen, slide.Shown);
        if (now) _slider.Stop();
        else _slider.Close(hidden);
        _shownAt = Environment.TickCount64; // trascinando, sono riapparse da chissà quanto
        _scanTimer.Start(); // quello che è successo intanto
    }

    /// <summary>Rotellina con Win, sullo schermo del mouse.</summary>
    /// <param name="carry">Porta con sé l'ultima finestra usata lì.</param>
    public void Step(int step, bool carry)
    {
        if (_dragging || _swiped != null || ScreenAt(MonitorOfCursor()) is not { } screen) return;
        int workspace = screen.Current + step;
        if (!carry) SwitchTo(screen, workspace);
        else if (screen.LastFocused[screen.Front] is { } window) SendTo(window, workspace);
    }

    /// <summary>Inizia a trascinare il workspace con il mouse.</summary>
    public void BeginSwipe()
    {
        if (_dragging || ScreenAt(MonitorOfCursor()) is not { IsReady: true } screen) return;
        LeaveOverview(now: true);
        if (_aside == screen) CloseAside(now: true);
        BeginSlide(screen); // se non si può, il cambio avviene quando si lascia il tasto
        _swiped = screen;
    }

    public void Swipe(int offset)
    {
        if (_swiped is not { } screen || _slide is not { } slide) return;
        int side = -Math.Sign(offset), workspace = screen.Current + side, height = screen.Inner.Height;
        if (workspace is < 0 or >= WorkspaceCount)
        {
            double limit = ElasticLimit * screen.Scale;
            _slider.Follow(-side * limit * (1 - Math.Exp(-Math.Abs(offset) / (3 * limit)))); // non c'è altro: cede un po' e basta
            return;
        }
        if (slide.Shown.Add(workspace))
        {
            if (IsTiling) Arrange(screen, workspace);
            _slider.Enter(side, Show(screen, workspace));
        }
        _slider.Follow(Math.Clamp(offset, -height, height));
    }

    /// <summary>Lasciato il tasto: oltre un quarto dello schermo, o con un colpo veloce, si cambia workspace.</summary>
    public void EndSwipe(int offset, double speed)
    {
        if (_swiped is not { } screen) return;
        Swipe(offset);
        _swiped = null;
        int side = -Math.Sign(offset), workspace = screen.Current + side, height = screen.Inner.Height;
        double fast = 900 * screen.Scale;
        bool back = Math.Abs(speed) > fast && Math.Sign(speed) != Math.Sign(offset);
        bool enough = Math.Abs(offset) > height / 4 || (Math.Abs(speed) > fast && Math.Abs(offset) > 30 * screen.Scale);
        bool changes = side != 0 && enough && !back && workspace is >= 0 and < WorkspaceCount;

        if (_slide is not { } slide)
        {
            if (changes) SwitchTo(screen, workspace);
            return;
        }
        double left = Math.Clamp((changes ? height - Math.Abs(offset) : Math.Abs(offset)) / (double)height, 0, 1);
        if (changes) screen.Current = workspace;
        _slider.Release(changes ? -side * height : 0, SlideTime * Math.Clamp(left * 1.5, 0.5, 1), Arrived(slide));
        if (changes) FocusCurrent(screen);
    }
}
