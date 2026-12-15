using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using NovaShell.Controls;
using NovaShell.Services;
using NovaShell.Tiling;

namespace NovaShell.Views;

/// <summary>Le impostazioni di NovaShell. Ogni modifica si applica subito.</summary>
public sealed class SettingsWindow : Window
{
    private readonly Func<Action<Shortcut?>, bool> _captureShortcut;
    private readonly Action _cancelCapture;
    private readonly StackPanel _nav = new();
    private readonly StackPanel _page = new() { Margin = new Thickness(24, 4, 18, 18) };
    private readonly ScrollViewer _scroll;
    private readonly (string icon, string title, Action build)[] _pages;
    private static string ResetText => Lang.T("Ripristina i valori iniziali", "Restore defaults");
    private readonly TextBlock _resetLabel = Ui.Text(ResetText, 12, "SubtleTextBrush");
    private int _selected;

    /// <param name="captureShortcut">Intercetta la prossima combinazione con Win; falso se il tasto Win non è gestito da qui.</param>
    public SettingsWindow(Func<Action<Shortcut?>, bool> captureShortcut, Action cancelCapture, int page = 0)
    {
        _captureShortcut = captureShortcut;
        _cancelCapture = cancelCapture;
        _pages =
        [
            ("", Lang.T("Aspetto", "Appearance"), BuildAppearance),
            ("", Lang.T("Finestre", "Windows"), BuildWindows),
            ("", Lang.T("Pannelli", "Panels"), BuildPanels),
            ("", Lang.T("Scorciatoie", "Shortcuts"), BuildShortcuts),
            ("\uE770", Lang.T("Sistema", "System"), BuildSystem),
        ];

        Title = Lang.T("Impostazioni di NovaShell", "NovaShell settings");
        Width = 780;
        Height = 560;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        UseLayoutRounding = true;
        FontFamily = (FontFamily)FindResource("UiFont");
        SetResourceReference(ForegroundProperty, "TextBrush");

        _scroll = new ScrollViewer { Content = _page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        _scroll.Resources.Add(typeof(ScrollBar), new Style(typeof(ScrollBar), (Style)FindResource("SlimScrollBar")));

        var close = Ui.Button(Ui.Icon("", 12, "TextBrush"), Close);
        close.Padding = new Thickness(11);
        DockPanel.SetDock(close, Dock.Right);
        var header = new DockPanel { Margin = new Thickness(22, 12, 12, 8), Background = Brushes.Transparent };
        header.Children.Add(close);
        header.Children.Add(Ui.Text(Lang.T("Impostazioni", "Settings"), 17, bold: true));
        header.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        };

        var reset = Ui.Button(_resetLabel, ConfirmReset);
        reset.MouseLeave += (_, _) => _resetLabel.Text = ResetText;
        reset.Margin = new Thickness(0, 0, 0, 14);
        var side = new DockPanel { Width = 190, Margin = new Thickness(12, 4, 0, 0) };
        DockPanel.SetDock(reset, Dock.Bottom);
        side.Children.Add(reset);
        side.Children.Add(_nav);

        var body = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        body.Children.Add(header);
        body.Children.Add(side);
        body.Children.Add(_scroll);

        var frame = new Border { CornerRadius = new CornerRadius(22), BorderThickness = new Thickness(1), Child = body };
        frame.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        frame.SetResourceReference(Border.BorderBrushProperty, "OutlineBrush");
        Content = frame;

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !_capturing) Close();
        };
        Deactivated += (_, _) => StopCapture();
        Closed += (_, _) => StopCapture();
        Select(page);
    }

    private void Select(int index)
    {
        StopCapture();
        _selected = index;
        _nav.Children.Clear();
        for (int i = 0; i < _pages.Length; i++)
        {
            int target = i;
            var icon = Ui.Icon(_pages[i].icon, 15);
            icon.Margin = new Thickness(0, 0, 14, 0);
            var button = Ui.Button(new StackPanel
            { Orientation = Orientation.Horizontal, Children = { icon, Ui.Text(_pages[i].title, 13, bold: i == index) } }, () => Select(target));
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            button.Padding = new Thickness(16, 0, 16, 0);
            button.Height = 42;
            button.Margin = new Thickness(0, 0, 0, 4);
            if (i == index) button.SetResourceReference(BackgroundProperty, "ContainerHighBrush");
            _nav.Children.Add(button);
        }
        Rebuild();
        _scroll.ScrollToTop();
    }

    private void Rebuild()
    {
        _page.Children.Clear();
        _pages[_selected].build();
    }

    // ---------- Pagine ----------

    private void BuildAppearance()
    {
        var c = Config.Current;
        Section(Lang.T("Colori", "Colours"));
        Switch(Lang.T("Colori dallo sfondo", "Colours from the wallpaper"), Lang.T("Altrimenti scegli tu la tinta", "Otherwise you pick the hue"), c.AutoColor, v =>
        {
            Config.Set(x => x.AutoColor = v);
            Rebuild();
        });
        if (!c.AutoColor) HueSlider(c.Hue);
        Switch(Lang.T("Colora anche Windows", "Colour Windows too"), Lang.T("Modalità scura e colore principale per Esplora file, Impostazioni e altre app", "Dark mode and accent colour for File Explorer, Settings and other apps"),
            c.SyncWindows, v => Config.Set(x => x.SyncWindows = v));

        Section(Lang.T("Cornice", "Frame"));
        Slider(Lang.T("Spessore", "Thickness"), null, 4, 24, 1, c.FrameThickness, v => $"{v:0} px", v => Config.Set(x => x.FrameThickness = v), onRelease: true);
        Slider(Lang.T("Angoli", "Corners"), null, 8, 32, 1, c.CornerRadius, v => $"{v:0} px", v => Config.Set(x => x.CornerRadius = v), onRelease: true);

        Section("Desktop");
        Switch(Lang.T("Nascondi le icone", "Hide icons"), Lang.T("Solo finché NovaShell è aperta", "Only while NovaShell is open"), c.HideDesktopIcons, v => Config.Set(x => x.HideDesktopIcons = v));
        Action(Lang.T("Sfondo", "Wallpaper"), Lang.T("Cambia l'immagine del desktop", "Change the desktop picture"), Lang.T("Scegli…", "Choose…"), App.Instance.ChooseWallpaper);
        Action(Lang.T("Cartella degli sfondi", "Wallpaper folder"), c.WallpaperFolder.Length > 0 ? c.WallpaperFolder
            : Lang.T("Per sceglierli dal launcher con >sfondi. Ora: Wallpapers o Sfondi dentro Immagini, più quelli di Windows",
                     "To pick them from the launcher with >wallpaper. Now: Wallpapers inside Pictures, plus the ones from Windows"), Lang.T("Scegli…", "Choose…"), () =>
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog { InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures) };
            if (dialog.ShowDialog(this) != true) return;
            Config.Set(x => x.WallpaperFolder = dialog.FolderName);
            Rebuild();
        });
        Switch(Lang.T("Orologio", "Clock"), Lang.T("Grande, sullo sfondo", "Large, on the wallpaper"), c.DesktopClock, v =>
        {
            Config.Set(x => x.DesktopClock = v);
            Rebuild();
        });
        if (c.DesktopClock)
        {
            Row(Lang.T("Posizione", "Position"), null, Choices(c.ClockPlace, v => Config.Set(x => x.ClockPlace = v),
                (ClockPlace.Center, Lang.T("Centro", "Centre")), (ClockPlace.TopRight, Lang.T("Alto a destra", "Top right")),
                (ClockPlace.BottomRight, Lang.T("Basso a destra", "Bottom right")), (ClockPlace.BottomLeft, Lang.T("Basso a sinistra", "Bottom left"))));
        }

        Section(Lang.T("Animazioni", "Animations"));
        Slider(Lang.T("Durata", "Duration"), Lang.T("Per pannelli e finestre. A zero è tutto immediato", "For panels and windows. At zero, everything is instant"), 0, 2, 0.1, c.AnimationScale, v => v.ToString("P0", Lang.Culture),
            v => Config.Set(x => x.AnimationScale = v));
    }

    private void BuildWindows()
    {
        var c = Config.Current;
        Section("Tiling");
        Switch(Lang.T("Disponi le finestre a riquadri", "Tile windows"), null, c.Tiling, v => Config.Set(x => x.Tiling = v));
        Row(Lang.T("Disposizione", "Layout"), ShellAction.All.First(a => a.Id == "layout").Shortcut is { } next
                ? Lang.T($"{next.Label} la cambia solo nel workspace in uso", $"{next.Label} changes it in the current workspace only") : null,
            Choices(c.Layout, v => Config.Set(x => x.Layout = v),
                (TileLayout.Spiral, Lang.T("Spirale", "Spiral")), (TileLayout.Main, Lang.T("Principale e pila", "Main and stack")),
                (TileLayout.Columns, Lang.T("Colonne", "Columns"))));
        Slider(Lang.T("Spazio tra le finestre", "Space between windows"), null, 0, 32, 1, c.Gap, v => $"{v:0} px", v => Config.Set(x => x.Gap = v));
        Switch(Lang.T("Bordo colorato", "Coloured border"), Lang.T("Evidenzia la finestra attiva", "Highlights the active window"), c.ActiveBorder, v => Config.Set(x => x.ActiveBorder = v));
        Switch(Lang.T("Movimento animato", "Animated movement"), Lang.T("Le finestre scivolano al loro posto. La durata è in Aspetto", "Windows slide into place. The duration is in Appearance"),
            c.AnimateWindows, v => Config.Set(x => x.AnimateWindows = v));

        Section("Workspace");
        Switch(Lang.T("Gesti del mouse", "Mouse gestures"), Lang.T("Tenendo premuto Win: rotellina per cambiare workspace, con Shift porti anche la finestra; tasto centrale e trascini per farli scorrere",
                "While holding Win: scroll to change workspace, add Shift to bring the window along; drag with the middle button to slide between them"),
            c.WorkspaceGestures, v => Config.Set(x => x.WorkspaceGestures = v));

        if (App.Instance.WindowManager is { } windows) BuildRules(windows);
    }

    // ---------- Regole per le app ----------

    private AppRule? _openRule;
    private bool _addingRule;

    private void BuildRules(WindowManager windows)
    {
        var rules = Config.Current.Rules;
        Section(Lang.T("Regole per le app", "App rules"));
        Action(Lang.T("Aggiungi un'app", "Add an app"), Lang.T("Come e dove si apre. Vale dalla prossima volta che apri una sua finestra", "How and where it opens. Applies the next time you open one of its windows"),
            _addingRule ? Lang.T("Annulla", "Cancel") : Lang.T("Scegli…", "Choose…"), () =>
            {
                _addingRule = !_addingRule;
                Rebuild();
            });
        if (_addingRule)
        {
            var apps = windows.OpenApps().Where(a => !rules.Any(r => r.App.Equals(a.app, StringComparison.OrdinalIgnoreCase))).ToList();
            if (apps.Count == 0) Fixed(Lang.T("Nessun'altra app aperta", "No other app is open"), Lang.T("Aprine una e riprova", "Open one and try again"));
            foreach (var (app, name) in apps)
            {
                Action(name, app.Contains('!') ? Lang.T("App dello Store", "Store app") : app, Lang.T("Aggiungi", "Add"), () =>
                {
                    _addingRule = false;
                    _openRule = new AppRule { App = app, Name = name };
                    Config.Set(x => x.Rules.Add(_openRule));
                    Rebuild();
                });
            }
        }

        foreach (var rule in rules.ToList())
        {
            bool open = rule == _openRule;
            Action(rule.Name, Describe(rule, windows), open ? Lang.T("Fatto", "Done") : Lang.T("Modifica", "Edit"), () =>
            {
                _openRule = open ? null : rule;
                Rebuild();
            });
            if (!open) continue;

            Switch(Lang.T("Libera", "Floating"), Lang.T("Non entra nei riquadri", "Stays out of the tiles"), rule.Floating, v =>
            {
                Config.Set(_ => rule.Floating = v);
                Rebuild();
            });
            Switch(Lang.T("A scomparsa", "Scratchpad"), Lang.T("Si apre fra le finestre messe da parte", "Opens among the windows set aside"), rule.Aside, v =>
            {
                Config.Set(_ => rule.Aside = v);
                Rebuild();
            });
            if (!rule.Aside) Row("Workspace", null, Choices(rule.Workspace, v => Config.Set(_ => rule.Workspace = v),
                Enumerable.Range(0, WindowManager.WorkspaceCount + 1).Select(i => (i, i == 0 ? Lang.T("In uso", "Current") : $"{i}")).ToArray()));
            if (!rule.Aside && windows.Screens.Count > 1)
            {
                Row(Lang.T("Schermo", "Screen"), null, Choices(rule.Screen, v => Config.Set(_ => rule.Screen = v),
                    windows.Screens.Select((s, i) => (s.Name, ScreenName(i))).Prepend(("", Lang.T("In uso", "Current"))).ToArray()));
            }
            Action(Lang.T("Togli la regola", "Remove the rule"), null, Lang.T("Togli", "Remove"), () =>
            {
                _openRule = null;
                Config.Set(x => x.Rules.Remove(rule));
                Rebuild();
            });
            var last = (FrameworkElement)_page.Children[^1];
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () => last.BringIntoView());
        }
    }

    private static string ScreenName(int index) => index == 0 ? Lang.T("Principale", "Main") : Lang.T($"Schermo {index + 1}", $"Screen {index + 1}");

    private static string Describe(AppRule rule, WindowManager windows)
    {
        var parts = new List<string>();
        if (rule.Floating) parts.Add(Lang.T("Libera", "Floating"));
        if (rule.Aside) return string.Join(" · ", parts.Append(Lang.T("A scomparsa", "Scratchpad")));
        if (rule.Workspace > 0) parts.Add($"Workspace {rule.Workspace}");
        if (rule.Screen.Length > 0)
        {
            int index = windows.Screens.ToList().FindIndex(s => s.Name == rule.Screen);
            parts.Add(index >= 0 ? ScreenName(index) : Lang.T("Schermo scollegato", "Disconnected screen"));
        }
        return parts.Count > 0 ? string.Join(" · ", parts) : Lang.T("Ancora niente da fare: scegli qui sotto", "Nothing to do yet: choose below");
    }

    private void BuildPanels()
    {
        var c = Config.Current;
        Section(Lang.T("Apertura con il mouse", "Opening with the mouse"));
        Switch(Lang.T("Dashboard dal bordo in alto", "Dashboard from the top edge"), null, c.HoverTop, v => Config.Set(x => x.HoverTop = v));
        Switch(Lang.T("Volume dal bordo destro", "Volume from the right edge"), null, c.HoverRight, v => Config.Set(x => x.HoverRight = v));

        Section("Dashboard");
        Switch(Lang.T("Barre della musica", "Music bars"), Lang.T("Attorno alla copertina. L'audio si legge solo mentre si vedono, e non viene registrato", "Around the cover. Audio is read only while they are visible, and is never recorded"), c.MusicBars, v => Config.Set(x => x.MusicBars = v));

        Section("Launcher");
        Switch(Lang.T("Ricorda ciò che copi", "Remember what you copy"), Lang.T("Gli ultimi testi e immagini, da incollare di nuovo. Solo in memoria: spegnendo il PC spariscono", "The latest texts and images, to paste again. In memory only: they are gone when the PC is turned off"), c.ClipboardHistory, v => Config.Set(x => x.ClipboardHistory = v));
        Switch(Lang.T("Cerca anche tra i file", "Search your files too"), Lang.T("Solo per nome, senza Windows e i programmi. L'elenco resta in memoria", "By name only, leaving out Windows and programs. The list stays in memory"), c.FindFiles, v => Config.Set(x => x.FindFiles = v));

        Section(Lang.T("In gioco", "In game"));
        Row(Lang.T("Metriche dal bordo in alto", "Metrics from the top edge"), FrameCounter.IsAllowed
                ? Lang.T("Compaiono quando un gioco è a schermo intero. Si misura solo mentre si vedono", "Shown when a game is full screen. Measured only while visible")
                : Lang.T("Compaiono quando un gioco è a schermo intero. Per gli FPS Windows vuole che l'account sia nel gruppo «Performance Log Users»", "Shown when a game is full screen. For FPS, Windows requires your account to be in the «Performance Log Users» group"),
            Choices(c.GameStats, v => Config.Set(x => x.GameStats = v),
                (GameStatsMode.Full, Lang.T("Complete", "All")), (GameStatsMode.Fps, Lang.T("Solo FPS", "FPS only")), (GameStatsMode.Off, "No")));
        if (c.GameStats != GameStatsMode.Off)
            Row(Lang.T("Posizione", "Position"), null, Choices(c.GameStatsPlace, v => Config.Set(x => x.GameStatsPlace = v),
                (GameStatsPlace.Left, Lang.T("Sinistra", "Left")), (GameStatsPlace.Center, Lang.T("Centro", "Center")), (GameStatsPlace.Right, Lang.T("Destra", "Right"))));
        if (c.GameStats == GameStatsMode.Full)
        {
            Switch(Lang.T("Scheda video", "Graphics card"), null, c.GameGpu, v => Config.Set(x => x.GameGpu = v));
            Switch(Lang.T("Processore", "Processor"), null, c.GameCpu, v => Config.Set(x => x.GameCpu = v));
            Switch(Lang.T("Memoria", "Memory"), null, c.GameMemory, v => Config.Set(x => x.GameMemory = v));
            Switch(Lang.T("Rete", "Network"), null, c.GameNetwork, v => Config.Set(x => x.GameNetwork = v));
            Switch(Lang.T("Ora", "Time"), null, c.GameClock, v => Config.Set(x => x.GameClock = v));
        }

        Section(Lang.T("Notifiche", "Notifications"));
        Switch(Lang.T("Leggi le notifiche di Windows", "Read Windows notifications"), Lang.T("Restano sul tuo PC", "They stay on your PC"), c.Notifications, v => Config.Set(x => x.Notifications = v));
        Switch(Lang.T("Avvisi di NovaShell", "NovaShell banners"), Lang.T("Compaiono in alto a destra, nello stile della shell", "Shown at the top right, in the style of the shell"), c.Banners, v => Config.Set(x => x.Banners = v));
        if (c.Banners)
            Switch(Lang.T("Silenzio mentre giochi", "Quiet while you play"), Lang.T("Gli avvisi aspettano la fine del gioco, anche se usi l'altro schermo. Poi uno solo li riassume", "Banners wait until the game ends, even if you use the other screen. Then a single one sums them up"), c.QuietGames, v => Config.Set(x => x.QuietGames = v));
        Action(Lang.T("Avvisi di Windows", "Windows banners"), Lang.T("Per non vederli doppi, attiva «Non disturbare» in Windows: le notifiche continuano ad arrivare qui", "To avoid seeing them twice, turn on «Do not disturb» in Windows: notifications still arrive here"),
            Lang.T("Apri", "Open"), () => Process.Start(new ProcessStartInfo("ms-settings:notifications") { UseShellExecute = true }));
    }

    private void BuildShortcuts()
    {
        Section(Lang.T("Scorciatoie", "Shortcuts"));
        foreach (var action in ShellAction.All) ShortcutRow(action);

        Section(Lang.T("Fisse", "Fixed"));
        Fixed("Launcher", "Win");
        Fixed(Lang.T("Passa alla finestra accanto", "Move to the next window"), Lang.T("Win + frecce", "Win + arrows"));
        Fixed(Lang.T("Scambia con la finestra accanto o portala sull'altro schermo", "Swap with the next window, or send it to the other screen"), Lang.T("Win + Shift + frecce", "Win + Shift + arrows"));
        Fixed(Lang.T("Ridimensiona", "Resize"), Lang.T("Win + Ctrl + Shift + frecce", "Win + Ctrl + Shift + arrows"));
        Fixed(Lang.T("Cambia workspace", "Switch workspace"), "Win + 1…9");
        Fixed(Lang.T("Porta la finestra in un workspace", "Move the window to a workspace"), "Win + Shift + 1…9");
        Fixed(Lang.T("Chiudi NovaShell", "Close NovaShell"), "Ctrl + Alt + Shift + Q");
    }

    private void BuildSystem()
    {
        Section("Lingua · Language");
        Row(Lang.T("Lingua dell'interfaccia", "Interface language"), null, LanguageButtons());

        Section(Lang.T("Avvio", "Startup"));
        if (App.IsShellMode) Fixed(Lang.T("Avvia con Windows", "Start with Windows"), Lang.T("Sempre, al posto di explorer", "Always, in place of explorer"));
        else Row(Lang.T("Avvia con Windows", "Start with Windows"),
            Lang.T("«Per prima» copre lo schermo con lo sfondo finché la barra non è pronta: explorer si carica dietro, senza vedersi",
                   "«First» covers the screen with your wallpaper until the bar is ready: explorer loads behind it, out of sight"),
            Choices(Autostart.IsFirst ? 2 : Autostart.IsOn ? 1 : 0, when => { if (when == 2) Autostart.SetFirst(); else Autostart.Set(when == 1); },
                (0, "No"), (1, Lang.T("Dopo explorer", "After explorer")), (2, Lang.T("Per prima", "First"))));

        Section(Lang.T("File", "Files"));
        bool own = Config.Current.OwnFiles;
        Switch(Lang.T("Usa l'esplora file di NovaShell", "Use NovaShell's file manager"), Lang.T("Altrimenti la sua scorciatoia torna a Windows", "Otherwise its shortcut goes back to Windows"), own, v =>
        {
            Config.Set(x => x.OwnFiles = v);
            Rebuild();
        });
        if (own)
            Switch(Lang.T("Aprilo anche dagli altri programmi", "Open it from other programs too"), Lang.T("Le cartelle si aprono con quello di NovaShell finché è aperta. Se ha un problema si apre quello di Windows", "Folders open with NovaShell's while it is running. If it has a problem, the Windows one opens"),
                Config.Current.FilesDefault && Files.FolderDefault.IsOn, v =>
                {
                    Config.Set(x => x.FilesDefault = v);
                    Files.FolderDefault.Set(v); // anche se dopo un guasto si era spento da solo
                });

        Section("NovaShell");
        Fixed(Lang.T("Versione", "Version"), typeof(App).Assembly.GetName().Version!.ToString(3));
        Action(Lang.T("Log degli errori", "Error log"), Lang.T("Utile per segnalare un problema", "Useful for reporting a problem"), Lang.T("Apri cartella", "Open folder"),
            () => Process.Start(new ProcessStartInfo(App.DataFolder) { UseShellExecute = true }));
        bool sure = false;
        Action(Lang.T("Disinstalla", "Uninstall"), Lang.T(
            "Toglie l'avvio automatico e le impostazioni, rimette Windows com'era e chiude NovaShell. Poi cancella la cartella del programma, che si apre da sola",
            "Removes automatic start and settings, puts Windows back as it was and closes NovaShell. Then delete the program folder, which opens by itself"), Lang.T("Disinstalla", "Uninstall"), label =>
        {
            if (sure) App.Instance.Uninstall();
            sure = true;
            label.Text = Lang.T("Premi ancora", "Press again");
        });
    }

    private StackPanel Choices<T>(T selected, Action<T> choose, params (T value, string name)[] options)
    {
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (value, name) in options)
        {
            bool current = Equals(value, selected);
            var button = Ui.Button(Ui.Text(name, 11, current ? "OnAccentBrush" : "TextBrush"), () =>
            {
                choose(value);
                Rebuild();
            });
            button.Padding = new Thickness(10, 7, 10, 7);
            button.Margin = new Thickness(4, 0, 0, 0);
            button.SetResourceReference(BackgroundProperty, current ? "AccentBrush" : "ContainerHighBrush");
            buttons.Children.Add(button);
        }
        return buttons;
    }

    private StackPanel LanguageButtons()
    {
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (code, name) in new[] { ("", Lang.T("Come Windows", "Same as Windows")), ("it", "Italiano"), ("en", "English") })
        {
            bool current = Config.Current.Language == code;
            var button = Ui.Button(Ui.Text(name, 12, current ? "OnAccentBrush" : "TextBrush"), () =>
            {
                if (current) return;
                Config.Set(c => c.Language = code);
                App.Instance.ReopenSettings(_selected); // i testi si scelgono quando la finestra nasce
            });
            button.Padding = new Thickness(14, 8, 14, 8);
            button.Margin = new Thickness(6, 0, 0, 0);
            button.SetResourceReference(BackgroundProperty, current ? "AccentBrush" : "ContainerHighBrush");
            buttons.Children.Add(button);
        }
        return buttons;
    }

    private void ConfirmReset()
    {
        // Primo clic: chiede conferma. Spostando il mouse si annulla
        if (_resetLabel.Text == ResetText)
        {
            _resetLabel.Text = Lang.T("Premi ancora per confermare", "Press again to confirm");
            return;
        }
        _resetLabel.Text = ResetText;
        Config.Reset();
        Rebuild();
    }

    // ---------- Righe ----------

    private void Section(string title)
    {
        var text = Ui.Text(title, 12, "AccentBrush", bold: true);
        text.Margin = new Thickness(6, _page.Children.Count == 0 ? 0 : 14, 0, 8);
        _page.Children.Add(text);
    }

    private void Row(string title, string? detail, FrameworkElement control)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        text.Children.Add(Ui.Text(title));
        if (detail != null)
        {
            var subtitle = Ui.Text(detail, 11, "SubtleTextBrush");
            subtitle.TextWrapping = TextWrapping.Wrap;
            subtitle.Margin = new Thickness(0, 2, 0, 0);
            text.Children.Add(subtitle);
        }
        control.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(control, Dock.Right);
        var card = Ui.Card(new DockPanel { Children = { control, text } }, new Thickness(18, 10, 14, 10));
        card.MinHeight = 54;
        card.Margin = new Thickness(0, 0, 0, 6);
        _page.Children.Add(card);
    }

    private void Switch(string title, string? detail, bool value, Action<bool> changed)
    {
        var box = new CheckBox { IsChecked = value, Style = (Style)FindResource("Switch") };
        box.Click += (_, _) => changed(box.IsChecked == true);
        Row(title, detail, box);
    }

    private void Slider(string title, string? detail, double min, double max, double step, double value,
                        Func<double, string> format, Action<double> changed, bool onRelease = false)
    {
        var label = Ui.Text(format(value), 12, "SubtleTextBrush");
        label.Width = 46;
        label.TextAlignment = TextAlignment.Right;
        var slider = new Slider
        {
            Minimum = min, Maximum = max, Value = value, TickFrequency = step, SmallChange = step, LargeChange = step * 2,
            IsSnapToTickEnabled = true, IsMoveToPointEnabled = true, Width = 190, Style = (Style)FindResource("SlimSlider"),
        };
        slider.ValueChanged += (_, e) =>
        {
            label.Text = format(e.NewValue);
            if (!onRelease || Mouse.LeftButton != MouseButtonState.Pressed) changed(e.NewValue);
        };
        if (onRelease)
            slider.AddHandler(MouseLeftButtonUpEvent, new MouseButtonEventHandler((_, _) => changed(slider.Value)), handledEventsToo: true);
        Row(title, detail, new StackPanel { Orientation = Orientation.Horizontal, Children = { slider, label } });
    }

    private void HueSlider(double hue)
    {
        var rainbow = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        for (int i = 0; i <= 12; i++) rainbow.GradientStops.Add(new GradientStop(Theme.Preview(i * 30), i / 12.0));
        var slider = new Slider
        {
            Maximum = 360, Value = hue, IsMoveToPointEnabled = true, Width = 236,
            Style = (Style)FindResource("SlimSlider"), Background = rainbow, Tag = "hue",
        };
        slider.ValueChanged += (_, e) => Config.Set(x => x.Hue = e.NewValue);
        Row(Lang.T("Tinta", "Hue"), null, slider);
    }

    private void Action(string title, string? detail, string button, Action click) => Action(title, detail, button, _ => click());

    private void Action(string title, string? detail, string button, Action<TextBlock> click)
    {
        var label = Ui.Text(button, 12);
        var control = Ui.Button(label, () => click(label));
        control.Padding = new Thickness(16, 8, 16, 8);
        control.SetResourceReference(BackgroundProperty, "ContainerHighBrush");
        Row(title, detail, control);
    }

    private void Fixed(string title, string keys)
    {
        var text = Ui.Text(keys, 12, "SubtleTextBrush");
        text.Margin = new Thickness(0, 0, 6, 0);
        Row(title, null, text);
    }

    // ---------- Scorciatoie ----------

    private bool _capturing;

    private void ShortcutRow(ShellAction action)
    {
        var label = Ui.Text(action.Shortcut?.Label ?? Lang.T("Nessuna", "None"), 12, action.Shortcut == null ? "SubtleTextBrush" : "TextBrush");
        Button change = null!;
        change = Ui.Button(label, () =>
        {
            StopCapture();
            Rebuild(); // rimette a posto un'altra riga rimasta in attesa
            Capture(action);
        });
        change.Padding = new Thickness(16, 8, 16, 8);
        change.MinWidth = 120;
        change.Tag = action;
        change.SetResourceReference(BackgroundProperty, "ContainerHighBrush");

        var remove = Ui.Button(Ui.Icon("", 10, "SubtleTextBrush"), () =>
        {
            action.Assign(null);
            Rebuild();
        });
        remove.Padding = new Thickness(8);
        remove.Margin = new Thickness(4, 0, 0, 0);
        remove.ToolTip = Lang.T("Togli la scorciatoia", "Remove the shortcut");
        remove.Visibility = action.Shortcut == null ? Visibility.Hidden : Visibility.Visible;
        Row(action.Title, null, new StackPanel { Orientation = Orientation.Horizontal, Children = { change, remove } });
    }

    private void Capture(ShellAction action)
    {
        var label = FindLabel(action);
        _capturing = _captureShortcut(shortcut =>
        {
            _capturing = false;
            if (shortcut is { } s)
            {
                if (ShellAction.IsReserved(s))
                {
                    label.Text = Lang.T($"{s.Label} è occupata", $"{s.Label} is taken");
                    return;
                }
                action.Assign(s);
            }
            Rebuild();
        });
        label.Text = _capturing ? Lang.T("Premi Win + …", "Press Win + …") : Lang.T("Non disponibile", "Not available");
        label.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
    }

    private TextBlock FindLabel(ShellAction action) =>
        _page.Children.OfType<Border>().Select(b => ((DockPanel)b.Child).Children[0]).OfType<StackPanel>()
             .Select(p => p.Children[0]).OfType<Button>().Where(b => ReferenceEquals(b.Tag, action)).Select(b => (TextBlock)b.Content).First();

    private void StopCapture()
    {
        if (!_capturing) return;
        _capturing = false;
        _cancelCapture();
    }
}
