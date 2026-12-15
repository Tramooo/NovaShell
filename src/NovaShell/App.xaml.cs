using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using ManagedShell;
using ManagedShell.AppBar;
using ManagedShell.Common.Helpers;
using Microsoft.Win32;
using NovaShell.Files;
using NovaShell.Services;
using NovaShell.Tiling;
using NovaShell.Views;

namespace NovaShell;

public partial class App : Application
{
    internal const string SingleInstanceName = @"Local\NovaShell.SingleInstance";
    private static Mutex? _singleInstance;

    private ShellManager? _shellManager;
    private readonly List<(ScreenFrame frame, Drawers drawers, ScreenSpace? space)> _surfaces = new(); // una per schermo, la principale per prima
    private string _screens = "";
    private SystemStatus? _status;
    private WindowManager? _windows;
    private NotificationService? _notifications;
    private ClipboardHistory? _clips;
    private GameWatcher? _games;
    private GameStrip? _gameStrip;
    private SettingsWindow? _settings;
    private DispatcherTimer? _colorTimer, _frameTimer, _screenTimer;
    private (string colors, string frame, bool icons, bool files, bool folders) _applied;
    /// <summary>NovaShell è al posto della taskbar, non accanto: gestisce finestre, tasto Win e colori di Windows.</summary>
    private bool _replacesTaskbar;
    private WallpaperService? _wallpaper;
    private readonly List<WallpaperWindow> _wallpaperWindows = new();
    private HotkeyService? _hotkeys;
    private WinKeyService? _winKey;
    private bool _started;
    private readonly List<CoverWindow> _covers = new();
    private readonly HashSet<IntPtr> _cloaked = new();
    private DispatcherTimer? _coverTimer;
    /// <summary>C'è solo mentre NovaShell parte prima di explorer: se lo si trova all'avvio, la volta prima è andata male.</summary>
    private static string StartingFile => Path.Combine(DataFolder, "avvio.txt");

    /// <summary>True quando NovaShell è la shell di Windows al posto di explorer.</summary>
    public static bool IsShellMode { get; private set; }

    public static App Instance => (App)Current;

    public static readonly string DataFolder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NovaShell");

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // L'esplora file: stesso programma, ma un processo a parte che non tocca barra, finestre e impostazioni
        if (e.Args.Contains(FilesClient.HostArgument, StringComparer.OrdinalIgnoreCase))
        {
            FilesHost.Start(this);
            return;
        }

        // Usato da restore-explorer.ps1: rimette a posto quello che una chiusura improvvisa può aver lasciato
        if (e.Args.Contains("--restore", StringComparer.OrdinalIgnoreCase))
        {
            WindowManager.ShowLeftovers();
            WindowsColors.Restore();
            TaskbarGuard.Restore();
            DesktopIcons.Show(true);
            FolderDefault.Set(false);
            Shutdown();
            return;
        }

        if (!BecomeSingleInstance())
        {
            Shutdown();
            return;
        }

        Directory.CreateDirectory(DataFolder);
        DispatcherUnhandledException += (_, ex) =>
        {
            Log("Errore non gestito", ex.Exception);
            ex.Handled = true; // una shell non deve morire per un errore della UI

            if (!_started)
            {
                // Avvio fallito: senza barra l'utente resterebbe davanti a uno schermo vuoto.
                ShowExplorerTaskbar();
                ExplorerHost.ShowTaskbars();
                RestoreExplorer();
                Environment.Exit(1);
            }
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) =>
        {
            Log("Errore fatale", ex.ExceptionObject as Exception);
            WindowManager.ShowLeftovers();
            WindowsColors.Restore();
            ShowExplorerTaskbar();
            if (!_started) ExplorerHost.ShowTaskbars();
            if (IsShellMode || !_started) RestoreExplorer();
        };
        // Uscendo dall'account la taskbar va lasciata com'era
        SessionEnding += (_, _) => ShowExplorerTaskbar();

        // --shell forza la modalità shell (utile per i test); altrimenti la deduciamo dal registro.
        // Se invece Windows la avvia per prima, explorer lo carica lei, dietro a una copertura.
        bool first = !ExplorerHost.IsRunning && (Autostart.IsFirst || e.Args.Contains(Autostart.FirstArgument, StringComparer.OrdinalIgnoreCase));
        IsShellMode = e.Args.Contains("--shell", StringComparer.OrdinalIgnoreCase)
                      || (!first && EnvironmentHelper.IsAppConfiguredAsShell && !ExplorerHost.IsRunning);
        // Senza questo ManagedShell crede che ci sia explorer e non riserva lo spazio di barra e cornice.
        EnvironmentHelper.IsAppRunningAsShell = IsShellMode;
        // --beside, per lo sviluppo: accanto alla taskbar, senza toccare finestre, tasto Win e colori
        bool hideExplorerTaskbar = !IsShellMode && !e.Args.Contains("--beside", StringComparer.OrdinalIgnoreCase);

        // Avvisa Windows che la shell è pronta (alcune app aspettano questo segnale).
        if (IsShellMode) ShellHelper.SetShellReadyEvent();

        _wallpaper = new WallpaperService(); // prima delle finestre: imposta anche i colori
        if (first) await StartExplorerBehind();
        if (!Config.Current.Welcomed && new WelcomeWindow().ShowDialog() != true)
        {
            if (IsShellMode) RestoreExplorer();
            Shutdown();
            return;
        }

        var config = ShellManager.DefaultShellConfig;
        config.MultiMonAwareTasksService = true;
        _shellManager = new ShellManager(config);

        if (hideExplorerTaskbar)
        {
            TaskbarGuard.Remember();
            _shellManager.ExplorerHelper.HideExplorerTaskbar = true;
        }

        hideExplorerTaskbar &= !IsShellMode; // explorer non è partito: si va avanti senza
        _replacesTaskbar = IsShellMode || hideExplorerTaskbar;
        Theme.SyncWindows = _replacesTaskbar && Config.Current.SyncWindows;
        if (Theme.SyncWindows) _wallpaper.ReapplyColors();
        if (IsShellMode) ShowWallpaper();
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;

        _games = new GameWatcher(_shellManager.FullScreenHelper);
        _notifications = new NotificationService(_games);
        _notifications.Changed += () =>
        {
            foreach (var (frame, _, _) in _surfaces) frame.ShowUnseen(_notifications.HasUnseen);
        };
        _clips = new ClipboardHistory();
        _status = new SystemStatus();
        if (_replacesTaskbar) _windows = new WindowManager();
        BuildFrames();
        _gameStrip = new GameStrip(_games,
            monitor => _surfaces.Select(s => s.frame).FirstOrDefault(f => f.Screen.HMonitor == monitor));
        if (Config.Current.HideDesktopIcons) DesktopIcons.Show(false);
        _started = true;
        if (first) _ = Uncover();
        Later.Run(60000, RefreshFileNames); // non all'accensione, quando il disco è già impegnato

        _hotkeys = new HotkeyService();
        // Alt+Spazio: launcher
        _hotkeys.Register(ModifierKeys.Alt, Key.Space, ToggleLauncher);
        // Ctrl+Alt+Shift+E: via di fuga, chiude NovaShell e riapre explorer
        _hotkeys.Register(ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift, Key.E, RestoreExplorerAndExit);
        // Ctrl+Alt+Shift+Q: chiude NovaShell
        _hotkeys.Register(ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift, Key.Q, ExitShell);

        if (_replacesTaskbar)
        {
            // Senza la taskbar il menu Start è fuori posto: il tasto Win apre il launcher
            _winKey = new WinKeyService(_hotkeys, ToggleLauncher, BuildShortcuts()) { VolumeKey = OnVolumeKey };
            _ = new WinMouseService(_winKey)
            {
                Step = _windows!.Step, DragBegan = _windows.BeginSwipe, DragMoved = _windows.Swipe, DragEnded = _windows.EndSwipe,
            };
        }

        if (IsShellMode)
        {
            // Explorer avvia i programmi di "Esecuzione automatica": senza di lui lo facciamo noi.
            _ = Task.Run(StartupRunner.RunAll);
        }

        if (File.Exists(FilesClient.GivenUpFile))
        {
            File.Delete(FilesClient.GivenUpFile);
            Config.Set(c => c.FilesDefault = false);
        }
        _applied = Snapshot();
        if (_applied.files) Later.Run(5000, PrepareFiles); // prima ciò che si vede
        FolderDefault.Set(_applied.folders);
        Config.Changed += ApplySettings;
    }

    /// <summary>Copre gli schermi con lo sfondo e carica explorer dietro.</summary>
    private async Task StartExplorerBehind()
    {
        // La volta prima NovaShell si è fermata a metà: niente copertura, così se ricapita resta comunque explorer
        bool failed = File.Exists(StartingFile);
        if (failed) Log("L'ultimo avvio prima di explorer non è finito: questa volta explorer parte in vista");
        else
        {
            File.WriteAllText(StartingFile, "");
            // Al primo avvio c'è il benvenuto, che la copertura nasconderebbe
            if (Config.Current.Welcomed)
            {
                foreach (var screen in AppBarScreen.FromAllScreens())
                {
                    var cover = new CoverWindow(screen, _wallpaper!.CurrentPath);
                    _covers.Add(cover);
                    cover.Show();
                }
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle); // disegnata, prima di andare avanti
                WindowTools.Appearing = Conceal;
                _coverTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(10), DispatcherPriority.Send, (_, _) => KeepCovered(), Dispatcher);
                ExplorerHost.HideTaskbars();
            }
        }
        ShellHelper.SetShellReadyEvent(); // Windows toglie la schermata di benvenuto

        if (await ExplorerHost.StartAsync(TimeSpan.FromSeconds(30))) return;
        Log("Explorer non è partito: NovaShell continua senza");
        ExplorerHost.StopHiding();
        IsShellMode = EnvironmentHelper.IsAppRunningAsShell = true;
    }

    /// <summary>
    /// Barra, cornice e finestre si rimettono davanti da sole mentre si sistemano:
    /// la copertura torna ogni volta in cima, e quelle di NovaShell restano invisibili finché non hanno finito.
    /// </summary>
    private void KeepCovered()
    {
        if (_covers.Count == 0) return;
        var covers = _covers.Select(WindowTools.HandleOf).ToList();
        foreach (IntPtr window in WindowTools.OwnWindows())
            if (!covers.Contains(window)) Conceal(window);
        foreach (var cover in _covers) cover.Raise();
    }

    private void Conceal(IntPtr window)
    {
        if (_cloaked.Add(window)) WindowTools.Cloak(window, true);
    }

    /// <summary>Barra e cornice sono pronte: toglie la copertura appena sono disegnate.</summary>
    private async Task Uncover()
    {
        KeepCovered();
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        await Task.Delay(400);
        _coverTimer?.Stop();
        WindowTools.Appearing = null;
        KeepCovered();
        foreach (IntPtr window in _cloaked) WindowTools.Cloak(window, false);
        _cloaked.Clear();
        await Task.Delay(50);
        foreach (var cover in _covers) cover.FadeOut();
        _covers.Clear();
        ExplorerHost.StopHiding(); // da qui ci pensa ManagedShell
        File.Delete(StartingFile);
    }

    private static List<AppBarScreen> AllScreens() => AppBarScreen.FromAllScreens().OrderByDescending(s => s.Primary).ToList();

    private static string Describe(IEnumerable<AppBarScreen> screens) =>
        string.Join(" | ", screens.Select(s => $"{s.DeviceName} {s.HMonitor} {s.Bounds} {s.Primary}"));

    /// <summary>Barra, cornice e pannelli su ogni schermo.</summary>
    private void BuildFrames()
    {
        CloseFrames();
        var screens = AllScreens();
        _screens = Describe(screens);
        var spaces = _windows?.SetScreens(screens.Select(s => (s.DeviceName, s.HMonitor)));
        for (int i = 0; i < screens.Count; i++)
        {
            var frame = new ScreenFrame(_shellManager!, screens[i], _status!);
            var space = spaces?[i];
            if (space != null)
            {
                frame.AttachWorkspaces(_windows!, space);
                frame.LayoutChanged += () => _windows?.SetArea(space, frame.InnerBounds, frame.Scale);
            }
            frame.Show();
            frame.ShowUnseen(_notifications!.HasUnseen);
            var drawers = new Drawers(frame, _notifications, _status!);
            frame.AttachDrawers(drawers);
            _surfaces.Add((frame, drawers, space));
        }
    }

    private void CloseFrames()
    {
        foreach (var (frame, drawers, _) in _surfaces)
        {
            drawers.Close();
            frame.Close();
        }
        _surfaces.Clear();
    }

    /// <summary>I pannelli dello schermo in uso.</summary>
    private Drawers? ActiveDrawers
    {
        get
        {
            if (_surfaces.Count == 0) return null;
            var active = _windows?.ActiveScreen;
            return (_surfaces.FirstOrDefault(s => s.space == active).drawers) ?? _surfaces[0].drawers;
        }
    }

    // ---------- Impostazioni ----------

    /// <summary>Le impostazioni che richiedono lavoro quando cambiano.</summary>
    private static (string colors, string frame, bool icons, bool files, bool folders) Snapshot()
    {
        var c = Config.Current;
        return ($"{c.AutoColor} {c.Hue} {c.SyncWindows}", $"{c.FrameThickness} {c.CornerRadius} {c.Language}", c.HideDesktopIcons, c.OwnFiles, c.OwnFiles && c.FilesDefault);
    }

    private void ApplySettings()
    {
        var now = Snapshot();
        if (now.colors != _applied.colors) Delay(ref _colorTimer, 100, () =>
        {
            Theme.SyncWindows = _replacesTaskbar && Config.Current.SyncWindows;
            if (!Theme.SyncWindows) WindowsColors.Restore();
            _wallpaper?.ReapplyColors();
        });
        if (now.frame != _applied.frame) Delay(ref _frameTimer, 250, () =>
        {
            // Barra e bordi riservano spazio a Windows: con misure nuove conviene ricrearli
            if (_shellManager != null) BuildFrames();
            if (_settings != null) NativeWindows.Focus(WindowTools.HandleOf(_settings)); // la cornice nuova le toglie il focus
            if (IsShellMode && _wallpaper != null) ShowWallpaper(); // ha un menu, da rifare se cambia la lingua
        });
        if (now.icons != _applied.icons) DesktopIcons.Show(!now.icons);
        if (now.files != _applied.files) _ = Task.Run(now.files ? FilesClient.Prepare : FilesClient.Leave);
        if (now.folders != _applied.folders) FolderDefault.Set(now.folders);
        _applied = now;

        _winKey?.SetShortcuts(BuildShortcuts());
        _notifications?.ApplySettings();
        _clips?.ApplySettings();
        if (!Config.Current.FindFiles) FileNames.Forget();
        _windows?.ApplySettings();
    }

    private static void PrepareFiles()
    {
        if (Config.Current.OwnFiles) _ = Task.Run(FilesClient.Prepare);
    }

    /// <summary>La finestra nuova va attivata appena compare: NovaShell non è in primo piano, e Windows da solo non lo fa.</summary>
    public void OpenFiles()
    {
        _windows?.Await("NovaShell");
        FilesClient.OpenInBackground();
    }

    /// <summary>Una cartella, o un file scelto dentro la sua, con l'esplora file preferito.</summary>
    public void ShowInFiles(string? folder, string? select = null)
    {
        if (!Config.Current.OwnFiles)
        {
            _ = Task.Run(() => WindowsExplorer.Open(folder, select));
            return;
        }
        _windows?.Await("NovaShell");
        FilesClient.OpenInBackground(folder, select);
    }

    /// <summary>Aggiorna l'elenco dei file per il launcher. Mai durante un gioco: il disco serve a lui.</summary>
    public void RefreshFileNames()
    {
        if (Config.Current.FindFiles && _games is not { IsPlaying: true }) FileNames.Refresh();
    }

    /// <summary>Trascinando un cursore arrivano molti cambi: agisce quando si ferma.</summary>
    private static void Delay(ref DispatcherTimer? timer, int milliseconds, Action action)
    {
        if (timer == null)
        {
            var created = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
            created.Tick += (_, _) =>
            {
                created.Stop();
                action();
            };
            timer = created;
        }
        timer.Stop();
        timer.Start();
    }

    /// <summary>Ricrea la finestra, per esempio in un'altra lingua.</summary>
    public void ReopenSettings(int page)
    {
        _settings?.Close();
        ShowSettings(page);
    }

    public void ShowSettings() => ShowSettings(0);

    private void ShowSettings(int page)
    {
        if (_settings == null)
        {
            _settings = new SettingsWindow(done => _winKey?.Capture(done) == true, () => _winKey?.CancelCapture(), page);
            _settings.Closed += (_, _) => _settings = null;
            _settings.Show();
        }
        NativeWindows.Focus(WindowTools.HandleOf(_settings));
    }

    /// <summary>Al posto dell'indicatore di Windows si apre il pannello del volume, con gli stessi passi da 2%.</summary>
    private void OnVolumeKey(int direction)
    {
        if (direction == 0) _status?.ToggleMute();
        else _status?.ChangeVolume(direction * 0.02);
        ActiveDrawers?.ShowLevels();
    }

    /// <summary>Restituisce il nome del processo che avrà la finestra.</summary>
    private static string OpenTerminal()
    {
        try
        {
            Process.Start(new ProcessStartInfo("wt.exe") { UseShellExecute = true });
            return "WindowsTerminal";
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Process.Start(new ProcessStartInfo("powershell.exe") { UseShellExecute = true }); // Terminale di Windows non installato
            return "powershell";
        }
    }

    /// <summary>False se NovaShell è già aperta. Aspetta un po', perché durante un riavvio la vecchia può essere in chiusura.</summary>
    private static bool BecomeSingleInstance()
    {
        _singleInstance = new Mutex(false, SingleInstanceName);
        try
        {
            return _singleInstance.WaitOne(TimeSpan.FromSeconds(8));
        }
        catch (AbandonedMutexException)
        {
            return true; // la vecchia istanza è terminata senza rilasciarlo: ora è nostro
        }
    }

    /// <summary>Combinazioni con il tasto Win, sul modello di Hyprland.</summary>
    private Dictionary<(ModifierKeys, Key), Action> BuildShortcuts()
    {
        const ModifierKeys none = ModifierKeys.None, shift = ModifierKeys.Shift;
        var windows = _windows!;
        var keys = new Dictionary<(ModifierKeys, Key), Action>();
        foreach (var action in ShellAction.All)
        {
            if (action.Shortcut is not { } shortcut) continue;
            if (action.Id == "clipboard" && !Config.Current.ClipboardHistory) continue; // la combinazione torna a Windows
            if (action.Id == "files" && !Config.Current.OwnFiles) continue;
            keys[(shortcut.Modifiers, shortcut.Key)] = action.Id switch
            {
                "dashboard" => ToggleDashboard,
                "quick" => ToggleQuick,
                "session" => ToggleSession,
                "settings" => ShowSettings,
                "terminal" => () => windows.Await(OpenTerminal()),
                "browser" => () => { if (Browser.Open() is { } app) windows.Await(app); },
                "files" => OpenFiles,
                "close" => windows.CloseActive,
                "maximize" => windows.ToggleMaximize,
                "float" => windows.ToggleFloating,
                "clipboard" => () => ActiveDrawers?.ToggleClipboard(),
                "capture" => CaptureScreen,
                "gamestats" => () => _gameStrip?.Next(),
                "overview" => windows.ToggleOverview,
                "aside" => windows.ToggleAside,
                "setaside" => windows.SetAside,
                "tiling" => windows.ToggleTiling,
                "layout" => windows.NextLayout,
                _ => throw new InvalidOperationException(action.Id),
            };
        }
        foreach (var (key, direction) in new[]
                 { (Key.Left, Direction.Left), (Key.Up, Direction.Up), (Key.Right, Direction.Right), (Key.Down, Direction.Down) })
        {
            keys[(none, key)] = () => windows.MoveFocus(direction);
            keys[(shift, key)] = () => windows.MoveWindow(direction);
            // Win+Ctrl+frecce resta a Windows: cambia desktop virtuale
            keys[(ModifierKeys.Control | shift, key)] = () => windows.Resize(direction);
        }
        for (int i = 0; i < WindowManager.WorkspaceCount; i++)
        {
            int workspace = i;
            keys[(none, Key.D1 + i)] = () => windows.SwitchTo(workspace);
            keys[(shift, Key.D1 + i)] = () => windows.SendTo(workspace);
        }
        return keys;
    }

    /// <summary>Si sceglie una zona o una finestra: l'immagine, o il suo testo, finisce negli appunti.</summary>
    public void CaptureScreen()
    {
        IntPtr foreground = WindowTools.GetForegroundWindow();
        // Se è di NovaShell è la cattura stessa, già aperta: richiamandola si annulla
        if (NativeWindows.IsFullScreen(foreground) && NativeWindows.ProcessOf(foreground) != Environment.ProcessId)
        {
            // Coprire un gioco a schermo intero potrebbe ridurlo a icona: lì ci pensa lo strumento di Windows
            try
            {
                Process.Start(new ProcessStartInfo("ms-screenclip:") { UseShellExecute = true });
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                Log("Strumento di cattura di Windows non disponibile", ex);
            }
            return;
        }
        bool hidden = false;
        foreach (var (_, drawers, _) in _surfaces) hidden |= drawers.HideCapture();
        if (hidden) WindowTools.WaitForScreen();
        CaptureWindow.Start(AllScreens(), async (image, monitor, wantsText) =>
        {
            var text = wantsText ? await ScreenText.Read(image) : null;
            bool copied = text == null ? await ScreenShot.Copy(image) : text.State == ScreenTextState.Found && Files.FileClipboard.SetText(text.Text);
            var drawers = _surfaces.FirstOrDefault(s => s.frame.Screen.HMonitor == monitor).drawers ?? ActiveDrawers;
            if (text == null) drawers?.ShowCapture(image, copied);
            else drawers?.ShowText(text, copied);
        });
    }

    /// <summary>Uno solo per volta, anche con più schermi.</summary>
    public void ReceiveFromPhone()
    {
        if (!_surfaces.Any(s => s.drawers.ReceivesFromPhone)) ActiveDrawers?.ReceiveFromPhone();
    }

    public void ToggleLauncher() => ActiveDrawers?.ToggleLauncher();
    public void ToggleDashboard() => ActiveDrawers?.ToggleDashboard();
    public void ToggleQuick() => ActiveDrawers?.ToggleQuick();
    public void ToggleSession() => ActiveDrawers?.ToggleSession();

    public WallpaperService? Wallpaper => _wallpaper;

    public ClipboardHistory? Clips => _clips;

    /// <summary>Null accanto alla taskbar di Windows, dove le finestre non sono gestite da qui.</summary>
    public WindowManager? WindowManager => _windows;

    /// <summary>Senza explorer lo sfondo è una finestra: l'orologio le sta davanti.</summary>
    public void SendWallpaperToBack()
    {
        foreach (var window in _wallpaperWindows) window.SendToBack();
    }

    public void ChooseWallpaper() => _wallpaper?.Choose();

    private void ShowWallpaper()
    {
        CloseWallpaper();
        foreach (var screen in AppBarScreen.FromAllScreens())
        {
            var window = new WallpaperWindow(screen, _wallpaper!);
            _wallpaperWindows.Add(window);
            window.Show();
        }
    }

    private void CloseWallpaper()
    {
        foreach (var window in _wallpaperWindows) window.Close();
        _wallpaperWindows.Clear();
    }

    /// <summary>Se per un istante non trova monitor, .NET inventa uno schermo "DISPLAY" grande quanto tutti insieme.</summary>
    private static bool IsReal(string deviceName) => deviceName.StartsWith(@"\\.\", StringComparison.Ordinal);

    /// <summary>Un gioco riconosciuto in quell'istante risulta sullo schermo finto: gli angoli della cornice gli resterebbero davanti.</summary>
    /// <param name="all">Anche quelli già a posto: una cornice appena creata non sa ancora che ci sono.</param>
    private void FixFullScreenApps(bool all)
    {
        var apps = _shellManager!.FullScreenHelper.FullScreenApps;
        foreach (var app in apps.Where(a => all || !a.screen.IsVirtualScreen && !IsReal(a.screen.DeviceName)).ToList())
        {
            apps.Remove(app);
            if (!app.screen.IsVirtualScreen) app.screen = ScreenInfo.Create(System.Windows.Forms.Screen.FromHandle(app.hWnd));
            apps.Add(app);
        }
    }

    /// <summary>Schermo collegato, scollegato o con una risoluzione nuova. Windows ci mette un po' e avvisa più volte.</summary>
    private void OnDisplayChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() => Delay(ref _screenTimer, 1200, () =>
    {
        if (_shellManager == null) return;
        _shellManager.FullScreenHelper.NotifyScreensChanged(); // .NET tiene in memoria gli schermi letti l'ultima volta
        var screens = AllScreens();
        if (screens.Count == 0 || screens.Any(s => !IsReal(s.DeviceName)))
        {
            OnDisplayChanged(sender, e); // Windows non ha ancora finito: si riprova tra poco
            return;
        }
        if (Describe(screens) == _screens)
        {
            FixFullScreenApps(all: false);
            foreach (var (frame, _, _) in _surfaces) frame.Realign();
            return;
        }
        BuildFrames();
        FixFullScreenApps(all: true);
        if (IsShellMode && _wallpaper != null) ShowWallpaper();
    }));

    private void ShowExplorerTaskbar()
    {
        try
        {
            if (_shellManager?.ExplorerHelper.HideExplorerTaskbar != true) return;
            _shellManager.ExplorerHelper.HideExplorerTaskbar = false;
            TaskbarGuard.Restore();
        }
        catch (Exception ex)
        {
            Log("Taskbar di Windows non ripristinata", ex);
        }
    }

    public void ExitShell()
    {
        Config.Changed -= ApplySettings;
        Config.Flush();
        _settings?.Close();
        _colorTimer?.Stop();
        _frameTimer?.Stop();
        _screenTimer?.Stop();
        _notifications?.Dispose();
        _clips?.Dispose();
        _gameStrip?.Close();
        _games?.Dispose();
        if (Config.Current.HideDesktopIcons) DesktopIcons.Show(true);
        FolderDefault.Set(false);
        if (!Task.Run(FilesClient.Leave).Wait(2000)) Log("L'esplora file non ha risposto alla chiusura");

        _winKey?.Dispose();
        _winKey = null;
        _hotkeys?.Dispose();
        _hotkeys = null;

        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        _windows?.Dispose();
        _windows = null;
        CloseFrames();
        _status?.Dispose();
        CloseWallpaper();
        _wallpaper?.Dispose();
        _wallpaper = null;

        WindowsColors.Restore();
        ShowExplorerTaskbar();
        _shellManager?.Dispose();
        _shellManager = null;

        Shutdown();
    }

    /// <summary>Cancella ogni traccia tranne la cartella del programma, che è in uso.</summary>
    public void Uninstall()
    {
        bool shell = IsShellMode;
        Autostart.RemoveAll();
        ExitShell();
        try
        {
            Directory.Delete(DataFolder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // un file ancora aperto: restano solo log e impostazioni
        }
        if (shell) RestoreExplorer();
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{Environment.ProcessPath}\"") { UseShellExecute = true });
    }

    public void RestoreExplorerAndExit()
    {
        ExitShell();
        RestoreExplorer();
    }

    private static void RestoreExplorer()
    {
        if (Process.GetProcessesByName("explorer").Length > 0) return;
        try
        {
            ExplorerHost.Start();
        }
        catch (Exception ex)
        {
            Log("Impossibile avviare explorer", ex);
        }
    }

    public static void Log(string message, Exception? ex = null)
    {
        try
        {
            File.AppendAllText(Path.Combine(DataFolder, "novashell.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{(ex != null ? Environment.NewLine + ex : "")}{Environment.NewLine}");
        }
        catch
        {
            // il log non deve mai far crashare la shell
        }
    }
}
