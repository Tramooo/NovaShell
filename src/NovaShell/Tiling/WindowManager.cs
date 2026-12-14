using System.IO;
using System.Windows.Threading;
using NovaShell.Services;
using static NovaShell.Tiling.NativeWindows;

namespace NovaShell.Tiling;

public sealed class ManagedWindow(IntPtr handle)
{
    public readonly IntPtr Handle = handle;
    public required ScreenSpace Screen;
    public int Workspace;
    /// <summary>Schermo e workspace da cui viene, se il suo schermo è stato scollegato.</summary>
    public (ScreenSpace screen, int workspace)? Home;
    public bool IsShown = true, IsMinimized, IsMaximized;
    /// <summary>Appena arrivata: entra insieme al bordo della finestra che le fa posto.</summary>
    public bool IsEntering;
    /// <summary>Finestre di dialogo nascoste insieme a questa.</summary>
    public readonly List<IntPtr> HiddenDialogs = new();
    /// <summary>Quando NovaShell l'ha mostrata o nascosta: Windows lo fa con un po' di ritardo.</summary>
    public string? Reappearance; // com'era quando è tornata in vista, per il registro
    public long ChangedAt;
    /// <summary>Bordo invisibile intorno alla finestra: si può misurare solo mentre è in vista.</summary>
    public WindowTools.PixelRect Margins;
    /// <summary>Ultimo posto assegnato. Se non ci è arrivata, di solito è perché ha una dimensione minima.</summary>
    public WindowTools.PixelRect? Target;
    /// <summary>La misura più piccola che accetta, per la parte che si vede: dichiarata da lei o scoperta provando.</summary>
    public int MinWidth, MinHeight;
    /// <summary>È più grande del suo posto e le è stato già chiesto di nuovo di stringersi.</summary>
    internal bool Insisted;
    internal long PlacedAt;
}

/// <param name="App">Processo o identificativo, come nelle regole.</param>
/// <param name="Id">Identificativo per Windows, come nell'elenco delle app; può essere vuoto.</param>
/// <param name="Workspace">Da 1 a 9; 0 per quello a scomparsa.</param>
public sealed record OpenWindow(IntPtr Handle, string App, string Id, string Name, string Title, int Workspace);

/// <summary>Uno schermo: ha i suoi workspace, indipendenti da quelli degli altri.</summary>
public sealed class ScreenSpace(WindowManager manager, string name)
{
    public readonly string Name = name;
    internal readonly TileTree[] Trees = Enumerable.Range(0, WindowManager.Aside + 1).Select(_ => new TileTree()).ToArray();
    /// <summary>Disposizioni scelte con la scorciatoia; null per quella delle impostazioni.</summary>
    internal readonly TileLayout?[] Layouts = new TileLayout?[WindowManager.Aside + 1];
    internal readonly ManagedWindow?[] LastFocused = new ManagedWindow?[WindowManager.Aside + 1];
    internal IntPtr Monitor;
    internal WindowTools.PixelRect Area, Inner;
    internal double Scale = 1;
    internal int Gap;

    public int Current { get; internal set; }
    /// <summary>Quello a cui si rivolgono le scorciatoie: il workspace in uso o, se è aperto, quello a scomparsa che gli sta sopra.</summary>
    internal int Front => manager.IsAsideOpen(this) ? WindowManager.Aside : Current;
    internal TileTree Tree => TreeOf(Front);

    /// <summary>Il workspace, con la sua disposizione aggiornata.</summary>
    internal TileTree TreeOf(int workspace)
    {
        Trees[workspace].Kind = Layouts[workspace] ?? (workspace == WindowManager.Aside ? TileLayout.Columns : Config.Current.Layout);
        return Trees[workspace];
    }

    internal bool IsReady => Area.Width > 0 && Area.Height > 0;

    public bool IsOccupied(int workspace) => manager.IsOccupied(this, workspace);
    public void SwitchTo(int workspace) => manager.SwitchTo(this, workspace);
}

/// <summary>
/// Dispone le finestre a riquadri e le divide in workspace, su ogni schermo.
/// Le finestre dei workspace non attivi sono nascoste: il loro elenco è su file, così si recuperano dopo un crash.
/// </summary>
public sealed partial class WindowManager : IDisposable
{
    public const int WorkspaceCount = 9;
    private const int SettleTime = 800;

    private readonly Dictionary<IntPtr, ManagedWindow> _windows = new();
    private readonly Dictionary<string, ScreenSpace> _known = new(); // anche quelli scollegati, che possono tornare
    private List<ScreenSpace> _screens = new(); // il primo è il principale
    private ScreenSpace? _active;
    private IntPtr _cursorMonitor;
    private readonly HashSet<IntPtr> _ignored = new();
    private readonly List<IntPtr> _hooks = new();
    private readonly WinEventProc _eventProc; // tiene vivo il delegato finché Windows lo usa
    private readonly DispatcherTimer _scanTimer, _watchTimer;
    private readonly WindowAnimator _animator = new();
    private readonly WorkspaceSlider _slider = new();
    private Slide? _slide;
    private const int LongestLaunch = 15000; // ms per aprirsi, anche a freddo
    private (string app, IntPtr from, long until)? _awaited;
    private long _shownAt; // ultima volta che è riapparso un workspace
    private ScreenSpace? _swiped; // schermo su cui si sta trascinando con il mouse
    private bool _dragging;
    private WindowTools.PixelRect _dragStart; // non il riquadro: alcune finestre rifiutano di stringersi quanto serve
    private ManagedWindow? _bordered;
    private TileLayout _layout = Config.Current.Layout;

    private static string HiddenFile => Path.Combine(App.DataFolder, "finestre-nascoste.txt");

    public static bool IsTiling => Config.Current.Tiling;

    /// <summary>Workspace attivo o finestre presenti cambiati.</summary>
    public event Action? Changed;

    /// <summary>Sono riapparse delle finestre. Alcune (il Terminale) tornano in fondo, anche dietro a ciò che sta sullo sfondo.</summary>
    public static event Action? Reappeared;

    public WindowManager()
    {
        _eventProc = OnWindowEvent;
        _scanTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        _scanTimer.Tick += (_, _) =>
        {
            _scanTimer.Stop();
            Scan();
        };
        // Rete di sicurezza: alcuni cambi (per esempio il pulsante Ingrandisci) non generano eventi
        _watchTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _watchTimer.Tick += (_, _) => Scan();
    }

    internal bool IsOccupied(ScreenSpace screen, int workspace) =>
        _windows.Values.Any(w => w.Screen == screen && w.Workspace == workspace);

    // ---------- Schermi ----------

    /// <summary>
    /// Schermi collegati, il principale per primo. Le finestre di uno schermo scollegato passano al principale
    /// e tornano indietro quando ricompare: succede anche solo spegnendo il monitor.
    /// </summary>
    public IReadOnlyList<ScreenSpace> SetScreens(IEnumerable<(string name, IntPtr monitor)> screens)
    {
        LeaveOverview(now: true);
        EndSlide(now: true);
        CloseAside(now: true);
        var before = _screens;
        _screens = screens.Select(s =>
        {
            if (!_known.TryGetValue(s.name, out var screen)) _known[s.name] = screen = new ScreenSpace(this, s.name);
            screen.Monitor = s.monitor;
            return screen;
        }).ToList();
        if (_active == null || !_screens.Contains(_active)) _active = _screens[0];

        foreach (var window in _windows.Values.ToList())
        {
            if (!_screens.Contains(window.Screen))
            {
                var home = window.Home ?? (window.Screen, window.Workspace);
                Transfer(window, _screens[0], window.Workspace);
                window.Home = home;
            }
            else if (window.Home is { } home && _screens.Contains(home.screen) && !before.Contains(home.screen))
                Transfer(window, home.screen, home.workspace);
        }
        SaveHidden();
        Changed?.Invoke();
        return _screens;
    }

    /// <summary>Area dentro la cornice di uno schermo. Quando ci sono tutte inizia la gestione delle finestre.</summary>
    public void SetArea(ScreenSpace screen, WindowTools.PixelRect inner, double scale)
    {
        (screen.Inner, screen.Scale) = (inner, scale);
        int gap = (int)Math.Round(Config.Current.Gap * scale);
        var area = new WindowTools.PixelRect
        { Left = inner.Left + gap, Top = inner.Top + gap, Right = inner.Right - gap, Bottom = inner.Bottom - gap };
        if (area.Width <= 0 || area.Height <= 0) return;
        (screen.Area, screen.Gap) = (area, gap);

        if (_hooks.Count > 0) Arrange();
        else if (_screens.All(s => s.IsReady)) Start();
    }

    /// <summary>Riprende spazi, tiling e bordo dalle impostazioni.</summary>
    public void ApplySettings()
    {
        if (_hooks.Count == 0) return;
        if (_layout != Config.Current.Layout)
        {
            // Scelta dalle impostazioni vale ovunque, anche dove se n'era presa un'altra
            _layout = Config.Current.Layout;
            foreach (var screen in _known.Values) Array.Clear(screen.Layouts);
        }
        foreach (var screen in _screens) SetArea(screen, screen.Inner, screen.Scale);
        Arrange();
        UpdateBorder();
    }

    private ScreenSpace? ScreenAt(IntPtr monitor) => _screens.FirstOrDefault(s => s.Monitor == monitor);

    /// <summary>Lo schermo su cui agiscono le scorciatoie: quello della finestra attiva o, sul desktop, quello del mouse.</summary>
    public ScreenSpace ActiveScreen
    {
        get
        {
            if (Active is { } window) return window.Screen;
            // Dopo un cambio di workspace con la tastiera il mouse può essere altrove: conta solo se poi si sposta
            IntPtr monitor = MonitorOfCursor();
            if (monitor != _cursorMonitor && ScreenAt(monitor) is { } screen) Activate(screen);
            return _active!;
        }
    }

    private void Activate(ScreenSpace screen) => (_active, _cursorMonitor) = (screen, MonitorOfCursor());

    /// <summary>Porta la finestra in un workspace, anche di un altro schermo, e la mostra o nasconde di conseguenza.</summary>
    private void Transfer(ManagedWindow window, ScreenSpace screen, int workspace, ManagedWindow? beside = null)
    {
        var tree = window.Screen.Trees[window.Workspace];
        bool tiled = tree.Find(window) != null;
        tree.Remove(window);
        ref var last = ref window.Screen.LastFocused[window.Workspace];
        if (last == window) last = tree.VisibleLeaves.FirstOrDefault()?.Window;

        (window.Screen, window.Workspace, window.Home) = (screen, workspace, null);
        window.ChangedAt = Environment.TickCount64; // finché non arriva risulta ancora sullo schermo di prima
        if (tiled) InsertTile(window, beside);
        bool shown = IsHere(screen, workspace);
        window.IsEntering = tiled && shown && window.IsShown;
        if (shown != window.IsShown) SetShown(window, shown);
    }

    /// <summary>Lo schermo più vicino in una direzione.</summary>
    private ScreenSpace? Beside(ScreenSpace from, Direction direction)
    {
        var a = from.Area;
        return _screens.Where(s => s != from && s.IsReady).Select(s =>
            (screen: s, distance: TileTree.Distance(a, s.Area, direction), overlap: TileTree.Overlap(a, s.Area, direction)))
            .Where(x => x.distance >= 0 && x.overlap > 0)
            .OrderBy(x => x.distance).ThenByDescending(x => x.overlap)
            .Select(x => x.screen).FirstOrDefault();
    }

    /// <summary>Il riquadro dello schermo accanto che si incontra per primo andando in una direzione.</summary>
    private static TileNode? Facing(ScreenSpace screen, WindowTools.PixelRect from, Direction direction) =>
        screen.Tree.VisibleLeaves
            .OrderBy(n => TileTree.Distance(from, n.Bounds, direction))
            .ThenByDescending(n => TileTree.Overlap(from, n.Bounds, direction))
            .FirstOrDefault();

    private void Start()
    {
        ShowLeftovers();
        _hooks.Add(Listen(EVENT_FOREGROUND, EVENT_FOREGROUND, _eventProc));
        _hooks.Add(Listen(EVENT_MOVESIZESTART, EVENT_MOVESIZEEND, _eventProc));
        _hooks.Add(Listen(EVENT_MINIMIZESTART, EVENT_MINIMIZEEND, _eventProc));
        _hooks.Add(Listen(EVENT_CREATE, EVENT_HIDE, _eventProc));
        _hooks.Add(Listen(EVENT_CLOAKED, EVENT_UNCLOAKED, _eventProc));
        Theme.Changed += UpdateBorder;
        Scan();
        OnForeground(WindowTools.GetForegroundWindow());
        _watchTimer.Start();
    }

    // ---------- Eventi di Windows ----------

    private void OnWindowEvent(IntPtr hook, uint ev, IntPtr h, int obj, int child, uint thread, uint time)
    {
        if (obj != 0 || child != 0 || h == IntPtr.Zero) return; // solo finestre, non i loro controlli
        switch (ev)
        {
            case EVENT_FOREGROUND:
                OnForeground(h);
                break;
            case EVENT_MOVESIZESTART:
                _dragging = true;
                EndSlide(now: true);
                _animator.Finish();
                _dragStart = VisibleRect(h);
                return;
            case EVENT_MOVESIZEEND:
                _dragging = false;
                OnDragged(h);
                return;
        }
        // Una finestra nuova va sistemata prima che si veda nel posto scelto dal suo programma
        if (ev is EVENT_SHOW or EVENT_UNCLOAKED && !_windows.ContainsKey(h) && !_ignored.Contains(h) && IsAppWindow(h)) Scan();
        else if (!_scanTimer.IsEnabled) _scanTimer.Start();
    }

    private void OnForeground(IntPtr h)
    {
        if (!_windows.TryGetValue(h, out var window)) return;
        window.Screen.LastFocused[window.Workspace] = window;
        Activate(window.Screen);
        UpdateBorder();
        // Si è aperta o attivata una finestra vera: la panoramica non serve più
        if (_overview != null && !_leaving && h == WindowTools.GetForegroundWindow())
            LeaveOverview(window.Screen == _overview ? window.Workspace : null, now: window.Screen == _overview);
        if (_aside != window.Screen) return;
        if (window.Workspace == Aside) StackAside();
        else if (h == WindowTools.GetForegroundWindow()) CloseAside(); // si è passati a una finestra che c'è sotto
    }

    private void OnDragged(IntPtr h)
    {
        if (!_windows.TryGetValue(h, out var window) || (!IsTiling && window.Workspace != Aside) || IsZoomed(h)) return;
        var (screen, tree) = (window.Screen, window.Screen.Trees[window.Workspace]);
        if (tree.Find(window) is not { } tile) return;

        window.Target = null; // deve tornare al suo posto anche se non è cambiato
        var rect = VisibleRect(h);
        if (Math.Abs(rect.Width - _dragStart.Width) <= 4 && Math.Abs(rect.Height - _dragStart.Height) <= 4)
        {
            // Spostata: si scambia con il riquadro sotto il mouse, altrimenti torna al suo posto
            var (x, y) = Cursor();
            TileNode? Under(TileTree tiles) => tiles.VisibleLeaves.FirstOrDefault(n =>
                x >= n.Bounds.Left && x < n.Bounds.Right && y >= n.Bounds.Top && y < n.Bounds.Bottom);

            if (ScreenAt(MonitorOfCursor()) is { } other && other != screen)
            {
                Transfer(window, other, other.Front, Under(other.Tree)?.Window); // su un altro schermo: va ad abitare lì
                OnForeground(h);
                Arrange();
                Changed?.Invoke();
                return;
            }
            var target = Under(tree);
            if (target != null && target != tile) (tile.Window, target.Window) = (target.Window, tile.Window);
        }
        else tree.ResizeTo(tile, _dragStart, rect, screen.Gap);
        Arrange();
    }

    /// <summary>Confronta le finestre aperte con quelle conosciute.</summary>
    private void Scan()
    {
        // Se gli schermi sono cambiati si aspetta SetScreens: intanto Windows sposta le finestre per conto suo
        // Durante uno scorrimento si vedono anche finestre di altri workspace
        if (_dragging || _slide != null || MonitorCount() != _screens.Count) return;
        bool changed = false;
        long now = Environment.TickCount64;
        IntPtr foreground = WindowTools.GetForegroundWindow();
        ManagedWindow? wanted = null;

        foreach (var window in _windows.Values.ToList())
        {
            IntPtr h = window.Handle;
            bool settled = now - window.ChangedAt > SettleTime;
            if (!IsWindow(h))
            {
                Forget(window);
                changed = true;
            }
            else if (IsHere(window.Screen, window.Workspace))
            {
                if ((IsTiling || window.Workspace == Aside) && settled && LearnSize(window)) changed = true;
                bool minimized = IsIconic(h);
                if (settled && (!IsWindowVisible(h) || IsCloaked(h)))
                {
                    Forget(window); // chiusa nel tray
                    changed = true;
                    continue;
                }
                if (settled && !minimized && MovedTo(window) is { } screen)
                {
                    Transfer(window, screen, screen.Current);
                    if (h == foreground) OnForeground(h);
                    changed = true;
                }
                // Appena tornate in vista alcune (il Terminale) risultano ridotte a icona per un attimo: non si rifà la disposizione
                if (minimized && !settled) continue;
                bool maximized = IsZoomed(h);
                if (minimized == window.IsMinimized && maximized == window.IsMaximized) continue;
                // Difetto raro, visto una volta col Terminale: qualche dato per trovarne la causa
                if (minimized && !window.IsMinimized && window.Reappearance is { } how && now - window.ChangedAt < 3000)
                    App.Log($"{AppOf(h)} è a icona {now - window.ChangedAt} ms dopo essere tornata nel workspace ({how})");
                (window.IsMinimized, window.IsMaximized) = (minimized, maximized);
                changed = true;
            }
            else if (settled && IsWindowVisible(h))
            {
                // Il programma si è mostrato da solo, per esempio aprendo un link: se è in primo piano lo si segue
                if (h == foreground) wanted = window;
                else SetShown(window, false);
            }
        }

        foreach (IntPtr h in AllVisible())
        {
            if (_windows.ContainsKey(h) || _ignored.Contains(h) || !IsAppWindow(h) || ScreenAt(MonitorOf(h)) is not { } screen) continue;
            if (CanControl(h)) Add(h, screen);
            else _ignored.Add(h);
            changed = true;
        }
        _ignored.RemoveWhere(h => !IsWindow(h));

        if (now - _shownAt < 1000) Reappeared?.Invoke();
        if (wanted != null) Reveal(wanted);
        else if (changed)
        {
            Arrange();
            Changed?.Invoke();
            CloseEmptyAside();
        }
    }

    /// <summary>Porta l'utente dov'è la finestra.</summary>
    private void Reveal(ManagedWindow window)
    {
        if (window.Workspace == Aside) OpenAside(ActiveScreen);
        else SwitchTo(window.Screen, window.Workspace);
    }

    private static int Most(int value, int limit) => Math.Clamp(value, 0, Math.Max(0, limit));

    /// <summary>Chiede alla finestra quanto può stringersi.</summary>
    private static void Measure(ManagedWindow window)
    {
        var (width, height) = MinSize(window.Handle);
        var (area, margins) = (window.Screen.Area, window.Margins);
        window.MinWidth = Most(width - margins.Left - margins.Right, area.Width);
        window.MinHeight = Most(height - margins.Top - margins.Bottom, area.Height);
    }

    /// <summary>
    /// Alcune finestre hanno una dimensione minima ma non la dichiarano: si scopre perché restano più grandi del loro posto
    /// anche quando glielo si chiede una seconda volta. Vero se ora la disposizione va rifatta.
    /// </summary>
    private bool LearnSize(ManagedWindow window)
    {
        IntPtr h = window.Handle;
        if (window.Target is not { } target || window.Screen.Trees[window.Workspace].Find(window) == null || Environment.TickCount64 - window.PlacedAt < SettleTime
            || _animator.IsMoving(h) || IsIconic(h) || IsZoomed(h) || IsFullScreen(h)) return false;

        var seen = VisibleRect(h);
        bool wide = seen.Width > target.Width + 2, tall = seen.Height > target.Height + 2;
        if (!wide && !tall)
        {
            window.Insisted = false;
            return false;
        }
        if (!window.Insisted)
        {
            window.Insisted = true;
            Place(window, target);
            return false;
        }
        window.Insisted = false;
        var (width, height) = (window.MinWidth, window.MinHeight);
        if (wide) window.MinWidth = Most(seen.Width, window.Screen.Area.Width);
        if (tall) window.MinHeight = Most(seen.Height, window.Screen.Area.Height);
        return width != window.MinWidth || height != window.MinHeight;
    }

    /// <summary>Lo schermo su cui la finestra è stata portata da qualcun altro, oppure null se è sul suo.</summary>
    private ScreenSpace? MovedTo(ManagedWindow window)
    {
        IntPtr monitor = MonitorOf(window.Handle);
        if (monitor == window.Screen.Monitor || _animator.IsMoving(window.Handle)) return null;
        // Con una dimensione minima può sporgere dal riquadro fin sull'altro schermo: è ancora dove l'abbiamo messa
        var seen = VisibleRect(window.Handle);
        if (window.Target is { } target && Math.Abs(seen.Left - target.Left) <= 2 && Math.Abs(seen.Top - target.Top) <= 2) return null;
        return ScreenAt(monitor);
    }

    /// <summary>
    /// Una scorciatoia ha avviato un programma: la sua finestra va attivata appena compare. Windows da solo non lo fa,
    /// perché l'ha avviato NovaShell e non la finestra in uso.
    /// </summary>
    public void Await(string app) => _awaited = (app, WindowTools.GetForegroundWindow(), Environment.TickCount64 + LongestLaunch);

    private void FocusAwaited(IntPtr h)
    {
        if (_awaited is not { } awaited || !AppOf(h).Equals(awaited.app, StringComparison.OrdinalIgnoreCase)) return;
        _awaited = null;
        // Se intanto è stata attivata un'altra finestra non le si toglie il posto
        if (Environment.TickCount64 < awaited.until && WindowTools.GetForegroundWindow() == awaited.from) Focus(h);
    }

    private void Add(IntPtr h, ScreenSpace screen)
    {
        var rule = RuleFor(h);
        bool moved = false;
        if (rule?.Screen is { Length: > 0 } name && _screens.FirstOrDefault(s => s.Name == name) is { IsReady: true } wanted)
            (moved, screen) = (wanted != screen, wanted);
        if (rule?.Aside == true && _aside != null) screen = _aside;
        int workspace = rule switch { { Aside: true } => Aside, { Workspace: > 0 } => rule.Workspace - 1, _ => screen.Current };
        bool here = IsHere(screen, workspace);

        var window = new ManagedWindow(h) { Screen = screen, Workspace = workspace, IsMinimized = IsIconic(h) };
        bool opening = _watchTimer.IsEnabled; // non era già aperta all'avvio
        window.IsEntering = opening && here;
        if (moved || !here) window.ChangedAt = Environment.TickCount64;
        _windows[h] = window;
        if (IsResizable(h) && !IsProfilePicker(h) && rule?.Floating != true) InsertTile(window);
        if (moved && !window.IsMinimized && (!IsTiling || screen.Trees[workspace].Find(window) == null)) Center(window);
        FocusAwaited(h);
        if (h == WindowTools.GetForegroundWindow()) OnForeground(h);
        if (!here) SendAway(window, opening);

        // Molti programmi ripristinano la loro posizione appena dopo essersi aperti
        var again = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        again.Tick += (_, _) =>
        {
            again.Stop();
            if (_windows.ContainsValue(window)) Measure(window); // ora i suoi bordi sono quelli definitivi
            Arrange();
        };
        again.Start();
    }

    private static AppRule? RuleFor(IntPtr h)
    {
        if (Config.Current.Rules.Count == 0) return null;
        string app = AppOf(h);
        return Config.Current.Rules.FirstOrDefault(r => r.App.Equals(app, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// La finestra abita in un workspace che non si vede. Se l'ha appena aperta l'utente lo si segue, altrimenti sparisce e basta.
    /// Windows la porta in primo piano un attimo dopo averla mostrata: per saperlo bisogna aspettare.
    /// </summary>
    private void SendAway(ManagedWindow window, bool opening)
    {
        void Decide()
        {
            if (!_windows.ContainsValue(window) || IsHere(window.Screen, window.Workspace)) return;
            if (opening && WindowTools.GetForegroundWindow() == window.Handle) Reveal(window);
            else
            {
                SetShown(window, false);
                SaveHidden();
            }
        }
        if (!opening)
        {
            Decide();
            return;
        }
        var soon = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        soon.Tick += (_, _) =>
        {
            soon.Stop();
            Decide();
        };
        soon.Start();
    }

    /// <summary>Al centro del suo schermo, con la misura che ha se ci sta.</summary>
    private void Center(ManagedWindow window, int width = 0, int height = 0)
    {
        var (area, now) = (window.Screen.Area, VisibleRect(window.Handle));
        int w = Math.Min(width > 0 ? width : now.Width, area.Width), h = Math.Min(height > 0 ? height : now.Height, area.Height);
        int x = area.Left + (area.Width - w) / 2, y = area.Top + (area.Height - h) / 2;
        window.Target = null;
        Place(window, new WindowTools.PixelRect { Left = x, Top = y, Right = x + w, Bottom = y + h });
    }

    /// <summary>I programmi con una finestra aperta: processo e nome da mostrare.</summary>
    public IReadOnlyList<(string app, string name)> OpenApps() =>
        _windows.Keys.Select(h => (app: AppOf(h), h)).Where(a => a.app.Length > 0)
            .DistinctBy(a => a.app, StringComparer.OrdinalIgnoreCase).Select(a => (a.app, NameOf(a.h, a.app)))
            .OrderBy(a => a.Item2, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>Tutte le finestre, anche di altri workspace o a icona, per cercarle dal launcher.</summary>
    public IReadOnlyList<OpenWindow> OpenWindows() => _windows.Values.Select(Describe).Where(w => w.App.Length > 0).ToList();

    internal OpenWindow Describe(ManagedWindow w)
    {
        string app = AppOf(w.Handle);
        // Il nome di un programma si legge dal suo file: basta una volta. Quello delle app dello Store è il titolo, che cambia
        if (app.Contains('!') || !_names.TryGetValue(app, out string? name))
        {
            name = NameOf(w.Handle, app);
            if (!app.Contains('!')) _names[app] = name;
        }
        return new OpenWindow(w.Handle, app, app == "explorer" ? "Microsoft.Windows.Explorer" : IdOf(w.Handle), name, TitleOf(w.Handle), w.Workspace == Aside ? 0 : w.Workspace + 1);
    }

    private readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Porta l'utente alla finestra, dovunque sia.</summary>
    public void GoTo(IntPtr h)
    {
        if (_dragging || !_windows.TryGetValue(h, out var window)) return;
        window.Screen.LastFocused[window.Workspace] = window; // sarà lei quella attiva, arrivando
        if (window.Workspace != Aside) SwitchTo(window.Screen, window.Workspace);
        else if (_aside == null) OpenAside(ActiveScreen);
        if (IsIconic(h)) ShowWindowAsync(h, SW_RESTORE);
        Focus(h);
    }

    /// <summary>Gli schermi collegati, il principale per primo.</summary>
    public IReadOnlyList<ScreenSpace> Screens => _screens;

    /// <param name="beside">La finestra da dividere in due; altrimenti l'ultima usata.</param>
    private void InsertTile(ManagedWindow window, ManagedWindow? beside = null)
    {
        var screen = window.Screen;
        var tree = screen.TreeOf(window.Workspace);
        if (IsTiling || window.Workspace == Aside)
        {
            foreach (var other in tree.Leaves.Select(n => n.Window!).Append(window))
                if (IsZoomed(other.Handle)) ShowWindowAsync(other.Handle, SW_SHOWNOACTIVATE);
        }
        if (!_animator.IsMoving(window.Handle)) RectFor(window.Handle, default, ref window.Margins, measure: true);
        Measure(window);
        tree.Insert(window, beside ?? screen.LastFocused[window.Workspace], AreaOf(screen, window.Workspace, entering: window), screen.Gap);
        if (screen.IsReady) tree.Layout(AreaOf(screen, window.Workspace), screen.Gap); // serve a decidere il verso della prossima divisione
    }

    private void Forget(ManagedWindow window)
    {
        _windows.Remove(window.Handle);
        _animator.Forget(window.Handle);
        window.Screen.Trees[window.Workspace].Remove(window);
        ref var last = ref window.Screen.LastFocused[window.Workspace];
        if (last == window) last = null;
        if (_bordered == window) _bordered = null;
    }

    private void Arrange()
    {
        if (_dragging) return;
        foreach (var screen in _screens)
        {
            if (IsTiling && screen.IsReady) Arrange(screen, screen.Current);
        }
        if (_aside is { IsReady: true }) Arrange(_aside, Aside); // sempre in ordine, anche con il tiling sospeso
    }

    private void Arrange(ScreenSpace screen, int workspace)
    {
        var (tree, area) = (screen.TreeOf(workspace), AreaOf(screen, workspace));
        tree.Repack(area, screen.Gap);
        tree.Layout(area, screen.Gap);
        _animator.Together(() =>
        {
            foreach (var tile in tree.VisibleLeaves)
            {
                var window = tile.Window!;
                if (IsZoomed(window.Handle) || IsFullScreen(window.Handle)) continue;
                Place(window, Inside(window, tile.Bounds), window.IsEntering ? EntryOf(tile) : null);
                window.IsEntering = false;
            }
        });
    }

    /// <summary>Se il posto è più piccolo del minimo la finestra sporge: almeno che non esca dallo schermo.</summary>
    private static WindowTools.PixelRect Inside(ManagedWindow window, WindowTools.PixelRect bounds)
    {
        var area = window.Screen.Area;
        int width = Math.Max(bounds.Width, window.MinWidth), height = Math.Max(bounds.Height, window.MinHeight);
        int x = Math.Max(area.Left, Math.Min(bounds.Left, area.Right - width)), y = Math.Max(area.Top, Math.Min(bounds.Top, area.Bottom - height));
        return new WindowTools.PixelRect { Left = x, Top = y, Right = x + width, Bottom = y + height };
    }

    /// <summary>Il lato da cui la finestra accanto si ritira per farle posto; null se è sola.</summary>
    private static WindowTools.PixelRect? EntryOf(TileNode tile)
    {
        if (tile.Parent is not { First.HasVisible: true } split || split.Second != tile) return null;
        var entry = tile.Bounds;
        if (split.SideBySide) entry.Left = entry.Right;
        else entry.Top = entry.Bottom;
        return entry;
    }

    private void Place(ManagedWindow window, WindowTools.PixelRect bounds, WindowTools.PixelRect? enter = null)
    {
        var rect = RectFor(window.Handle, bounds, ref window.Margins, measure: !_animator.IsMoving(window.Handle));
        // Stesso posto di prima: la finestra l'ha rifiutato o si è spostata da sola, quindi niente animazione a ogni tentativo
        bool again = window.Target is { } last && last.Equals(bounds) && !_animator.IsMoving(window.Handle);
        if (!again) window.Insisted = false;
        window.PlacedAt = Environment.TickCount64;
        window.Target = bounds;
        _animator.MoveTo(window.Handle, window.Screen.Inner, bounds, rect, slide: !again && _slide?.Screen != window.Screen && _overview != window.Screen, enter);
    }

    private void UpdateBorder()
    {
        var active = _active?.LastFocused[_active.Front];
        if (_bordered != null && _bordered != active) SetBorder(_bordered.Handle, null);
        _bordered = active;
        if (active != null) SetBorder(active.Handle, Config.Current.ActiveBorder ? Theme.Accent : null);
    }

    // ---------- Comandi ----------

    /// <summary>La finestra attiva, se è gestita da qui.</summary>
    private ManagedWindow? Active =>
        _windows.GetValueOrDefault(WindowTools.GetForegroundWindow()) is { } w && w.Workspace == w.Screen.Front ? w : null;

    private static TileNode? ActiveTile(ScreenSpace screen, ManagedWindow? active) =>
        screen.Tree.Find(active ?? screen.LastFocused[screen.Front]);

    public void MoveFocus(Direction direction)
    {
        var screen = ActiveScreen;
        var tile = ActiveTile(screen, Active);
        var target = tile != null ? screen.Tree.Neighbor(tile, direction) : null;
        if (target == null && Beside(screen, direction) is { } other)
        {
            // Oltre il bordo si passa allo schermo accanto
            target = Facing(other, tile?.Bounds ?? screen.Area, direction);
            if (target == null)
            {
                Activate(other);
                Focus(GetShellWindow());
                UpdateBorder();
                return;
            }
        }
        if (tile == null) target ??= screen.Tree.VisibleLeaves.FirstOrDefault();
        if (target != null) Focus(target.Window!.Handle);
    }

    public void MoveWindow(Direction direction)
    {
        var screen = ActiveScreen;
        if (ActiveTile(screen, Active) is not { } tile) return;
        if (screen.Tree.Neighbor(tile, direction) is { } target) (tile.Window, target.Window) = (target.Window, tile.Window);
        else if (Beside(screen, direction) is { } other)
        {
            var window = tile.Window!;
            Transfer(window, other, other.Front, Facing(other, tile.Bounds, direction)?.Window);
            other.LastFocused[other.Front] = window;
            Activate(other);
            UpdateBorder();
            Changed?.Invoke();
            CloseEmptyAside();
        }
        Arrange();
    }

    public void Resize(Direction direction)
    {
        var screen = ActiveScreen;
        if (ActiveTile(screen, Active) is not { } tile) return;
        screen.Tree.Resize(tile, direction, 0.04);
        Arrange();
    }

    public void CloseActive()
    {
        if (Active is { } window) Close(window.Handle);
    }

    public void ToggleMaximize()
    {
        if (Active is { } window) ShowWindowAsync(window.Handle, IsZoomed(window.Handle) ? SW_RESTORE : SW_MAXIMIZE);
    }

    /// <summary>Toglie la finestra dai riquadri e la centra, o ce la rimette.</summary>
    public void ToggleFloating()
    {
        if (Active is not { } window) return;
        var screen = window.Screen;
        var tree = screen.Tree;
        if (tree.Find(window) == null)
        {
            if (!IsResizable(window.Handle)) return;
            screen.LastFocused[screen.Front] = null; // non può dividere sé stessa
            InsertTile(window);
            screen.LastFocused[screen.Front] = window;
        }
        else
        {
            tree.Remove(window);
            Center(window, screen.Area.Width * 6 / 10, screen.Area.Height * 7 / 10);
        }
        Arrange();
    }

    public void ToggleTiling()
    {
        Config.Set(c => c.Tiling = !c.Tiling);
    }

    /// <summary>Passa alla disposizione successiva, solo nel workspace in uso.</summary>
    public void NextLayout()
    {
        var screen = ActiveScreen;
        if (!IsTiling && screen.Front != Aside) return;
        screen.Layouts[screen.Front] = (TileLayout)(((int)screen.Tree.Kind + 1) % Enum.GetValues<TileLayout>().Length);
        Arrange();
    }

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
        var hidden = new List<IntPtr>();
        foreach (var window in workspaces.Where(w => w != screen.Current).SelectMany(w => On(screen, w)).Where(w => w.IsShown))
        {
            SetShown(window, false);
            hidden.AddRange(window.HiddenDialogs.Append(window.Handle));
        }
        SaveHidden();
        return hidden;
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
        if (!_slider.Begin(screen.Inner, leaving.SelectMany(w => VisibleOwned(w.Handle).Append(w.Handle)), carried?.Handle ?? IntPtr.Zero)) return false;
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

    // ---------- Finestre nascoste ----------

    /// <param name="fade">Sparisce con l'animazione di Windows invece che di colpo.</param>
    private static void SetShown(ManagedWindow window, bool shown, bool fade = false)
    {
        window.Reappearance = shown && !window.IsMinimized
            ? $"nascosta per {Environment.TickCount64 - window.ChangedAt} ms, già a icona: {IsIconic(window.Handle)}" : null;
        window.ChangedAt = Environment.TickCount64;
        window.IsShown = shown;
        if (shown)
        {
            // Il Terminale, nascosto, si riduce a icona da solo: chiedendogli di tornare com'era non perde tempo ad accorgersene
            NativeWindows.Show(window.Handle, IsIconic(window.Handle) && !window.IsMinimized ? SW_SHOWNOACTIVATE : SW_SHOWNA);
            foreach (IntPtr dialog in window.HiddenDialogs) NativeWindows.Show(dialog);
            window.HiddenDialogs.Clear();
        }
        else
        {
            foreach (IntPtr dialog in VisibleOwned(window.Handle))
            {
                if (!window.HiddenDialogs.Contains(dialog)) window.HiddenDialogs.Add(dialog);
                Hide(dialog, fade);
            }
            Hide(window.Handle, fade);
        }
    }

    private void SaveHidden()
    {
        if (_hooks.Count == 0) return; // non ancora partita: l'elenco è quello di una chiusura improvvisa, e va prima recuperato
        try
        {
            var hidden = _windows.Values.Where(w => !w.IsShown).SelectMany(w => w.HiddenDialogs.Append(w.Handle));
            File.WriteAllLines(HiddenFile, hidden.Select(h => $"{h} {ProcessOf(h)}"));
        }
        catch (IOException ex)
        {
            App.Log("Elenco delle finestre nascoste non salvato", ex);
        }
    }

    /// <summary>Riporta in vista le finestre rimaste nascoste se NovaShell è stata chiusa di colpo.</summary>
    public static void ShowLeftovers()
    {
        try
        {
            if (!File.Exists(HiddenFile)) return;
            foreach (string line in File.ReadAllLines(HiddenFile))
            {
                // Il processo evita di mostrare una finestra nuova che ha riusato lo stesso numero
                var parts = line.Split(' ');
                if (parts.Length == 2 && long.TryParse(parts[0], out long h) && ProcessOf(new IntPtr(h)).ToString() == parts[1])
                    NativeWindows.Show(new IntPtr(h));
            }
            File.Delete(HiddenFile);
        }
        catch (Exception ex)
        {
            App.Log("Finestre nascoste non recuperate", ex);
        }
    }

    /// <summary>NovaShell si sta chiudendo.</summary>
    internal bool IsClosing { get; private set; }

    public void Dispose()
    {
        IsClosing = true;
        _scanTimer.Stop();
        _watchTimer.Stop();
        LeaveOverview(now: true);
        _overviewWindow?.Close();
        EndSlide(now: true);
        CloseAside(now: true);
        _dim?.Close();
        _scanTimer.Stop();
        _slider.Dispose();
        _animator.Dispose();
        Theme.Changed -= UpdateBorder;
        foreach (IntPtr hook in _hooks) UnhookWinEvent(hook);
        _hooks.Clear();
        if (_bordered != null) SetBorder(_bordered.Handle, null);
        ShowLeftovers();
    }
}
