using System.IO;
using System.Windows.Threading;
using NovaShell.Services;
using static NovaShell.Tiling.NativeWindows;

namespace NovaShell.Tiling;

public sealed class ManagedWindow(IntPtr handle)
{
    public readonly IntPtr Handle = handle;
    public int Workspace;
    public bool IsMinimized, IsMaximized;
    /// <summary>Finestre di dialogo nascoste insieme a questa.</summary>
    public readonly List<IntPtr> HiddenDialogs = new();
    /// <summary>Quando NovaShell l'ha mostrata o nascosta: Windows lo fa con un po' di ritardo.</summary>
    public long ChangedAt;
    /// <summary>Bordo invisibile intorno alla finestra: si può misurare solo mentre è in vista.</summary>
    public WindowTools.PixelRect Margins;
    /// <summary>Ultimo posto assegnato. Se non ci è arrivata, di solito è perché ha una dimensione minima.</summary>
    public WindowTools.PixelRect? Target;
}

/// <summary>
/// Dispone le finestre a riquadri e le divide in workspace, sullo schermo principale.
/// Le finestre dei workspace non attivi sono nascoste: il loro elenco è su file, così si recuperano dopo un crash.
/// </summary>
public sealed class WindowManager : IDisposable
{
    public const int WorkspaceCount = 9;
    private const int SettleTime = 800;

    private readonly Dictionary<IntPtr, ManagedWindow> _windows = new();
    private readonly TileTree[] _trees = Enumerable.Range(0, WorkspaceCount).Select(_ => new TileTree()).ToArray();
    private readonly ManagedWindow?[] _lastFocused = new ManagedWindow?[WorkspaceCount];
    private readonly HashSet<IntPtr> _ignored = new();
    private readonly List<IntPtr> _hooks = new();
    private readonly WinEventProc _eventProc; // tiene vivo il delegato finché Windows lo usa
    private readonly DispatcherTimer _scanTimer, _watchTimer;
    private readonly WindowAnimator _animator = new();
    private WindowTools.PixelRect _area;
    private WindowTools.PixelRect _inner;
    private double _scale = 1;
    private int _gap;
    private bool _dragging;
    private WindowTools.PixelRect _dragStart; // non il riquadro: alcune finestre rifiutano di stringersi quanto serve
    private ManagedWindow? _bordered;

    private static string HiddenFile => Path.Combine(App.DataFolder, "finestre-nascoste.txt");

    public int Current { get; private set; }
    public static bool IsTiling => Config.Current.Tiling;

    /// <summary>Workspace attivo o finestre presenti cambiati.</summary>
    public event Action? Changed;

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

    public bool IsOccupied(int workspace) => _windows.Values.Any(w => w.Workspace == workspace);

    /// <summary>Area dentro la cornice. La prima chiamata avvia la gestione delle finestre.</summary>
    public void SetArea(WindowTools.PixelRect inner, double scale)
    {
        (_inner, _scale) = (inner, scale);
        int gap = (int)Math.Round(Config.Current.Gap * scale);
        var area = new WindowTools.PixelRect
        { Left = inner.Left + gap, Top = inner.Top + gap, Right = inner.Right - gap, Bottom = inner.Bottom - gap };
        if (area.Width <= 0 || area.Height <= 0 || area.Equals(_area)) return;
        (_area, _gap) = (area, gap);

        if (_hooks.Count == 0) Start();
        else Arrange();
    }

    /// <summary>Riprende spazi, tiling e bordo dalle impostazioni.</summary>
    public void ApplySettings()
    {
        if (_hooks.Count == 0) return;
        SetArea(_inner, _scale);
        Arrange();
        UpdateBorder();
    }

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
                _animator.Cancel(h);
                _dragStart = VisibleRect(h);
                return;
            case EVENT_MOVESIZEEND:
                _dragging = false;
                OnDragged(h);
                return;
        }
        if (!_scanTimer.IsEnabled) _scanTimer.Start();
    }

    private void OnForeground(IntPtr h)
    {
        if (!_windows.TryGetValue(h, out var window)) return;
        _lastFocused[window.Workspace] = window;
        UpdateBorder();
    }

    private void OnDragged(IntPtr h)
    {
        if (!IsTiling || !_windows.TryGetValue(h, out var window) || IsZoomed(h)) return;
        var tree = _trees[window.Workspace];
        if (tree.Find(window) is not { } tile) return;

        window.Target = null; // deve tornare al suo posto anche se non è cambiato
        var rect = VisibleRect(h);
        if (Math.Abs(rect.Width - _dragStart.Width) <= 4 && Math.Abs(rect.Height - _dragStart.Height) <= 4)
        {
            // Spostata: si scambia con il riquadro sotto il mouse, altrimenti torna al suo posto
            var (x, y) = Cursor();
            var target = tree.VisibleLeaves.FirstOrDefault(n =>
                x >= n.Bounds.Left && x < n.Bounds.Right && y >= n.Bounds.Top && y < n.Bounds.Bottom);
            if (target != null && target != tile) (tile.Window, target.Window) = (target.Window, tile.Window);
        }
        else tree.ResizeTo(tile, _dragStart, rect, _gap);
        Arrange();
    }

    /// <summary>Confronta le finestre aperte con quelle conosciute.</summary>
    private void Scan()
    {
        if (_dragging) return;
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
            else if (window.Workspace == Current)
            {
                bool minimized = IsIconic(h);
                if (settled && (!IsWindowVisible(h) || IsCloaked(h) || (!minimized && !IsOnPrimary(h))))
                {
                    Forget(window); // chiusa nel tray o portata su un altro schermo
                    changed = true;
                    continue;
                }
                // Appena tornate in vista alcune (il Terminale) risultano ridotte a icona per un attimo: non si rifà la disposizione
                if (minimized && !settled) continue;
                bool maximized = IsZoomed(h);
                if (minimized == window.IsMinimized && maximized == window.IsMaximized) continue;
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
            if (_windows.ContainsKey(h) || _ignored.Contains(h) || !IsAppWindow(h) || !IsOnPrimary(h)) continue;
            if (CanControl(h)) Add(h);
            else _ignored.Add(h);
            changed = true;
        }
        _ignored.RemoveWhere(h => !IsWindow(h));

        if (wanted != null) SwitchTo(wanted.Workspace);
        else if (changed)
        {
            Arrange();
            Changed?.Invoke();
        }
    }

    private void Add(IntPtr h)
    {
        var window = new ManagedWindow(h) { Workspace = Current, IsMinimized = IsIconic(h) };
        _windows[h] = window;
        if (IsResizable(h)) InsertTile(window);
        if (h == WindowTools.GetForegroundWindow()) OnForeground(h);

        // Molti programmi ripristinano la loro posizione appena dopo essersi aperti
        var again = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        again.Tick += (_, _) =>
        {
            again.Stop();
            Arrange();
        };
        again.Start();
    }

    private void InsertTile(ManagedWindow window)
    {
        var tree = _trees[window.Workspace];
        if (IsTiling)
        {
            foreach (var other in tree.Leaves.Select(n => n.Window!).Append(window))
                if (IsZoomed(other.Handle)) ShowWindowAsync(other.Handle, SW_SHOWNOACTIVATE);
        }
        tree.Insert(window, _lastFocused[window.Workspace]);
        tree.Layout(_area, _gap); // serve a decidere il verso della prossima divisione
    }

    private void Forget(ManagedWindow window)
    {
        _windows.Remove(window.Handle);
        _animator.Cancel(window.Handle);
        _trees[window.Workspace].Remove(window);
        for (int i = 0; i < WorkspaceCount; i++)
            if (_lastFocused[i] == window) _lastFocused[i] = null;
        if (_bordered == window) _bordered = null;
    }

    private void Arrange()
    {
        if (!IsTiling || _dragging) return;
        var tree = _trees[Current];
        tree.Layout(_area, _gap);
        foreach (var tile in tree.VisibleLeaves)
        {
            IntPtr h = tile.Window!.Handle;
            if (!IsZoomed(h) && !IsFullScreen(h)) Place(tile.Window, tile.Bounds);
        }
    }

    private void Place(ManagedWindow window, WindowTools.PixelRect bounds)
    {
        var rect = RectFor(window.Handle, bounds, ref window.Margins, measure: !_animator.IsMoving(window.Handle));
        // Stesso posto di prima: la finestra l'ha rifiutato o si è spostata da sola, quindi niente animazione a ogni tentativo
        bool again = window.Target is { } last && last.Equals(bounds) && !_animator.IsMoving(window.Handle);
        window.Target = bounds;
        _animator.MoveTo(window.Handle, rect, slide: !again);
    }

    private void UpdateBorder()
    {
        var active = _lastFocused[Current];
        if (_bordered != null && _bordered != active) SetBorder(_bordered.Handle, null);
        _bordered = active;
        if (active != null) SetBorder(active.Handle, Config.Current.ActiveBorder ? Theme.Accent : null);
    }

    // ---------- Comandi ----------

    /// <summary>La finestra attiva, se è gestita da qui.</summary>
    private ManagedWindow? Active => _windows.GetValueOrDefault(WindowTools.GetForegroundWindow()) is { } w && w.Workspace == Current ? w : null;

    private TileNode? ActiveTile => _trees[Current].Find(Active ?? _lastFocused[Current]);

    public void MoveFocus(Direction direction)
    {
        var tree = _trees[Current];
        var target = ActiveTile is { } tile ? tree.Neighbor(tile, direction) : tree.VisibleLeaves.FirstOrDefault();
        if (target != null) Focus(target.Window!.Handle);
    }

    public void MoveWindow(Direction direction)
    {
        if (ActiveTile is not { } tile || _trees[Current].Neighbor(tile, direction) is not { } target) return;
        (tile.Window, target.Window) = (target.Window, tile.Window);
        Arrange();
    }

    public void Resize(Direction direction)
    {
        if (ActiveTile is not { } tile) return;
        _trees[Current].Resize(tile, direction, 0.04);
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
        var tree = _trees[Current];
        if (tree.Find(window) == null)
        {
            if (!IsResizable(window.Handle)) return;
            _lastFocused[Current] = null; // non può dividere sé stessa
            InsertTile(window);
            _lastFocused[Current] = window;
        }
        else
        {
            tree.Remove(window);
            int w = _area.Width * 6 / 10, h = _area.Height * 7 / 10;
            int x = _area.Left + (_area.Width - w) / 2, y = _area.Top + (_area.Height - h) / 2;
            window.Target = null;
            Place(window, new WindowTools.PixelRect { Left = x, Top = y, Right = x + w, Bottom = y + h });
        }
        Arrange();
    }

    public void ToggleTiling()
    {
        Config.Set(c => c.Tiling = !c.Tiling);
    }

    public void SwitchTo(int workspace)
    {
        if (workspace == Current || workspace is < 0 or >= WorkspaceCount) return;
        int previous = Current;
        Current = workspace;

        Arrange(); // prima di mostrarle, così appaiono già al loro posto
        foreach (var window in _windows.Values.Where(w => w.Workspace == workspace)) SetShown(window, true);
        foreach (var window in _windows.Values.Where(w => w.Workspace == previous)) SetShown(window, false);
        SaveHidden();

        var target = _lastFocused[workspace] ?? _trees[workspace].VisibleLeaves.FirstOrDefault()?.Window;
        Focus(target?.Handle ?? GetShellWindow());
        UpdateBorder();
        Changed?.Invoke();
    }

    /// <summary>Porta la finestra attiva in un altro workspace e la segue.</summary>
    public void SendTo(int workspace)
    {
        if (workspace == Current || Active is not { } window) return;
        bool tiled = _trees[Current].Find(window) != null;
        _trees[Current].Remove(window);
        _lastFocused[Current] = _trees[Current].VisibleLeaves.FirstOrDefault()?.Window;

        window.Workspace = workspace;
        if (tiled) InsertTile(window);
        _lastFocused[workspace] = window;
        SwitchTo(workspace);
    }

    // ---------- Finestre nascoste ----------

    private static void SetShown(ManagedWindow window, bool shown)
    {
        window.ChangedAt = Environment.TickCount64;
        if (shown)
        {
            ShowWindowAsync(window.Handle, SW_SHOWNA);
            foreach (IntPtr dialog in window.HiddenDialogs) ShowWindowAsync(dialog, SW_SHOWNA);
            window.HiddenDialogs.Clear();
        }
        else
        {
            foreach (IntPtr dialog in VisibleOwned(window.Handle))
            {
                if (!window.HiddenDialogs.Contains(dialog)) window.HiddenDialogs.Add(dialog);
                ShowWindowAsync(dialog, SW_HIDE);
            }
            ShowWindowAsync(window.Handle, SW_HIDE);
        }
    }

    private void SaveHidden()
    {
        try
        {
            var hidden = _windows.Values.Where(w => w.Workspace != Current).SelectMany(w => w.HiddenDialogs.Append(w.Handle));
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
                    ShowWindowAsync(new IntPtr(h), SW_SHOWNA);
            }
            File.Delete(HiddenFile);
        }
        catch (Exception ex)
        {
            App.Log("Finestre nascoste non recuperate", ex);
        }
    }

    public void Dispose()
    {
        _scanTimer.Stop();
        _watchTimer.Stop();
        _animator.Dispose();
        Theme.Changed -= UpdateBorder;
        foreach (IntPtr hook in _hooks) UnhookWinEvent(hook);
        _hooks.Clear();
        if (_bordered != null) SetBorder(_bordered.Handle, null);
        ShowLeftovers();
    }
}
