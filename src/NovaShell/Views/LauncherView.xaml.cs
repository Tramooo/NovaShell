using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ManagedShell.Common.Helpers;
using NovaShell.Files;
using NovaShell.Services;
using NovaShell.Tiling;

namespace NovaShell.Views;

/// <summary>Un comando del launcher: si cercano scrivendo ">".</summary>
/// <param name="Confirm">Domanda da mostrare prima di eseguirlo; null se parte subito.</param>
public sealed record LauncherCommand(string Glyph, string Name, string Keyword, Action Run, string? Confirm = null);

/// <summary>Una finestra già aperta, anche in un altro workspace.</summary>
public sealed record LauncherWindow(OpenWindow Window, string Name, ImageSource? Icon)
{
    public string Detail => string.Join(" · ", new[]
    {
        Window.Workspace == 0 ? Lang.T("A scomparsa", "Scratchpad") : $"Workspace {Window.Workspace}",
        Window.Title == Name ? "" : Window.Title,
    }.Where(s => s.Length > 0));
}

/// <summary>Il risultato di un conto.</summary>
public sealed record LauncherResult(string Value);

/// <summary>Un file o una cartella del PC.</summary>
/// <param name="IsGone">È stato spostato o eliminato dopo l'ultima lettura.</param>
public sealed record LauncherFile(FileItem Item, bool IsGone)
{
    public string Glyph => FileIcons.Glyph(FileIcons.KindOf(Item));
    public string Name => Item.Name;
    public string Detail => IsGone ? Lang.T("Non c'è più", "No longer there") : Item.Place;
}

/// <summary>L'ultima voce, quando i file trovati sono più di quelli mostrati.</summary>
public sealed record LauncherMore(int Total)
{
    public string Name => Lang.T($"Mostra tutti ({Total:N0})", $"Show all ({Total:N0})");
}

public partial class LauncherView : UserControl, IDrawerContent
{
    // In comune tra gli schermi: l'elenco è lo stesso
    private static List<AppEntry> _apps = new();
    private static bool _loading;

    // Icone dei programmi aperti che non sono nell'elenco delle app
    private static readonly Dictionary<string, ImageSource?> _otherIcons = new(StringComparer.OrdinalIgnoreCase);

    private IReadOnlyList<OpenWindow> _windows = [];
    private string? _confirming; // parola del comando che aspetta la conferma
    private long _confirmingSince;
    private bool _enterDown; // tenere premuto Invio non vale come conferma

    private IntPtr _target; // finestra in cui incollare
    private bool _pasting;

    private const int FewFiles = 6, MostFiles = 500;
    private FileNames.Found? _files;
    private CancellationTokenSource? _finding;
    private bool _isOpen, _allFiles, _opening;
    private readonly HashSet<string> _gone = new(StringComparer.OrdinalIgnoreCase);

    private static string ClipsWord => Lang.T("appunti", "clipboard");
    private static string WallpaperWord => Lang.T("sfondi", "wallpaper");

    public event Action? CloseRequested;

    public LauncherView()
    {
        InitializeComponent();
        Wallpapers.Applied += () => CloseRequested?.Invoke();
        LoadApps(); // subito, così la prima apertura è già pronta
        FileNames.Changed += () => Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (_isOpen) FindFiles();
        });
    }

    public void OnOpened()
    {
        _windows = App.Instance.WindowManager?.OpenWindows() ?? [];
        _target = WindowTools.GetForegroundWindow(); // il launcher lo diventa subito dopo
        (_confirming, _enterDown, _isOpen) = (null, false, true);
        _gone.Clear();
        SearchBox.Text = string.Empty;
        ApplyFilter();
        // La finestra diventa attiva subito dopo: il focus va chiesto a quel punto
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => SearchBox.Focus());
        LoadApps();
        Later.Run(400 * Config.Current.AnimationScale, App.Instance.RefreshFileNames); // dopo l'animazione di apertura
    }

    public void OnClosed()
    {
        _isOpen = false;
        _finding?.Cancel();
        _files = null;
        Wallpapers.Close();
    }

    // ---------- File ----------

    /// <summary>Il testo da cercare tra i file; null se non è una ricerca di file.</summary>
    private string? FileQuery()
    {
        string query = SearchBox.Text.Trim();
        return Config.Current.FindFiles && query.Length >= FileNames.ShortestQuery && !query.StartsWith('>') ? query : null;
    }

    private async void FindFiles()
    {
        _finding?.Cancel();
        if (FileQuery() is not { } query)
        {
            _files = null;
            return;
        }
        var finding = _finding = new CancellationTokenSource();
        try
        {
            var found = await Task.Run(() => FileNames.Search(query, MostFiles, finding.Token), finding.Token);
            if (finding.IsCancellationRequested) return; // intanto si è scritto altro
            _files = found;
            ApplyFilter(keepSelection: true);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private IEnumerable<object> FileRows()
    {
        if (FileQuery() is not { } query || _files is not { } files) return [];
        // Finché non arrivano quelli nuovi restano i vecchi che vanno ancora bene, così l'elenco non lampeggia
        var items = files.Query == query ? files.Items : files.Items.Where(i => FileNames.Matches(i.Name, query));
        var rows = items.Take(_allFiles ? MostFiles : FewFiles).Select(i => (object)new LauncherFile(i, _gone.Contains(i.Path)));
        return _allFiles || files.Query != query || files.Total <= FewFiles ? rows : rows.Append(new LauncherMore(files.Total));
    }

    /// <param name="inFolder">Mostra la cartella che lo contiene invece di aprirlo.</param>
    private async Task Open(FileItem item, bool inFolder)
    {
        if (_opening) return;
        _opening = true;
        try
        {
            string query = SearchBox.Text;
            // Fuori da questo thread: un disco fermo impiega qualche secondo a ripartire
            bool exists = await Task.Run(() => item.IsFolder ? System.IO.Directory.Exists(item.Path) : System.IO.File.Exists(item.Path));
            if (!_isOpen || SearchBox.Text != query) return; // nel frattempo ha cambiato idea
            if (!exists)
            {
                _gone.Add(item.Path);
                ApplyFilter(keepSelection: true);
                return;
            }
            CloseRequested?.Invoke();
            if (inFolder || (!item.IsFolder && FileNames.IsProgram(item.Path))) App.Instance.ShowInFiles(item.Place, item.Path);
            else if (item.IsFolder) App.Instance.ShowInFiles(item.Path);
            else Launcher.Open(item.Path);
        }
        finally
        {
            _opening = false;
        }
    }

    // ---------- Comandi ----------

    private IEnumerable<LauncherCommand> Commands()
    {
        Action Closing(Action action) => () =>
        {
            CloseRequested?.Invoke();
            action();
        };

        yield return new("\uEB9F", Lang.T("Cambia sfondo", "Change wallpaper"), WallpaperWord, ShowWallpapers);
        yield return new("\uE713", Lang.T("Impostazioni di NovaShell", "NovaShell settings"), Lang.T("impostazioni", "settings"), Closing(App.Instance.ShowSettings));
        if (Config.Current.OwnFiles) yield return Closes(FilesCommand);
        if (Config.Current.ClipboardHistory)
            yield return new("\uE77F", Lang.T("Incolla qualcosa copiato prima", "Paste something copied earlier"), ClipsWord, ShowClips);
        yield return new("\uE722", Lang.T("Cattura lo schermo", "Capture the screen"), Lang.T("cattura", "capture"), () =>
        {
            CloseRequested?.Invoke();
            // Quando il launcher è sparito, o ci finirebbe dentro anche lui
            Later.Run(260 * Config.Current.AnimationScale + 60, App.Instance.CaptureScreen);
        });
        yield return new("\uE8EA", Lang.T("Ricevi foto e file dal telefono", "Receive photos and files from your phone"), Lang.T("telefono", "phone"),
            Closing(App.Instance.ReceiveFromPhone));
        if (App.Instance.WindowManager is { } windows)
        {
            yield return new("\uECA5", WindowManager.IsTiling ? Lang.T("Sospendi il tiling", "Pause tiling") : Lang.T("Riattiva il tiling", "Resume tiling"),
                "tiling", Closing(windows.ToggleTiling));
            if (WindowManager.IsTiling)
                yield return new("\uE8A9", Lang.T("Cambia disposizione in questo workspace", "Change the layout of this workspace"), Lang.T("disposizione", "layout"), Closing(windows.NextLayout));
        }
        yield return new("\uE72E", Lang.T("Blocca", "Lock"), Lang.T("blocca", "lock"), Closing(() => ShellHelper.Lock()));
        yield return new("\uE777", Lang.T("Riavvia il PC", "Restart the PC"), Lang.T("riavvia", "restart"), Closing(() => SessionView.RunShutdown("/r /t 0")),
            Lang.T("Riavviare? Premi di nuovo Invio", "Restart? Press Enter again"));
        yield return new("\uE7E8", Lang.T("Spegni il PC", "Shut down the PC"), Lang.T("spegni", "shutdown"), Closing(() => SessionView.RunShutdown("/s /t 0")),
            Lang.T("Spegnere? Premi di nuovo Invio", "Shut down? Press Enter again"));
    }

    private static LauncherCommand FilesCommand => new("\uE8B7", Lang.T("File", "Files"), "file", App.Instance.OpenFiles);

    private LauncherCommand Closes(LauncherCommand command) => command with
    {
        Run = () =>
        {
            CloseRequested?.Invoke();
            command.Run();
        },
    };

    /// <summary>Quelli pericolosi partono solo alla seconda richiesta, e non per un doppio clic.</summary>
    private void Run(LauncherCommand command)
    {
        if (command.Confirm == null)
        {
            command.Run();
            return;
        }
        long now = Environment.TickCount64;
        if (_confirming == command.Keyword)
        {
            if (!_enterDown && now - _confirmingSince > 600) command.Run();
            return;
        }
        (_confirming, _confirmingSince) = (command.Keyword, now);
        int index = Results.SelectedIndex;
        ApplyFilter();
        Results.SelectedIndex = index;
    }

    private void ShowWallpapers() => Type($">{WallpaperWord} ");

    public void ShowClips() => Type($">{ClipsWord} ");

    public bool ShowsClips => ClipsQuery(SearchBox.Text) != null;

    private void Type(string text)
    {
        SearchBox.Text = text;
        SearchBox.CaretIndex = text.Length;
    }

    private void Wallpapers_Click(object sender, RoutedEventArgs e)
    {
        if (Wallpapers.IsOpen) SearchBox.Text = "";
        else ShowWallpapers();
        SearchBox.Focus();
    }

    /// <summary>Quello che segue ">sfondi" o ">wallpaper", in qualunque lingua sia l'interfaccia; null se è un'altra ricerca.</summary>
    private static string? WallpaperQuery(string text) => QueryAfter(text, "sfondi", "sfondo", "wallpaper", "wallpapers");

    private static string? ClipsQuery(string text) => Config.Current.ClipboardHistory ? QueryAfter(text, "appunti", "clipboard") : null;

    private static string? QueryAfter(string text, params string[] commands)
    {
        var words = text.StartsWith('>') ? text[1..].TrimStart().Split(' ', 2) : [];
        return words.Length > 0 && commands.Contains(words[0], StringComparer.OrdinalIgnoreCase)
            ? words.ElementAtOrDefault(1)?.Trim() ?? "" : null;
    }


    /// <summary>Legge app e icone su un thread a parte, per non disturbare l'animazione di apertura.</summary>
    private void LoadApps()
    {
        if (_loading) return;
        _loading = true;

        var current = _apps;
        var thread = new Thread(() =>
        {
            var fresh = AppCatalog.LoadApps();
            bool changed = !fresh.Select(a => a.ParsingName).SequenceEqual(current.Select(a => a.ParsingName));
            var apps = changed ? fresh : current;
            if (changed)
            {
                var icons = current.Where(a => a.Icon != null).GroupBy(a => a.ParsingName)
                                   .ToDictionary(g => g.Key, g => g.First().Icon);
                foreach (var app in apps)
                    if (icons.TryGetValue(app.ParsingName, out var icon)) app.Icon = icon;

                Dispatcher.BeginInvoke(() =>
                {
                    _apps = apps;
                    ApplyFilter();
                });
            }

            // Le icone sono "congelate", quindi si possono assegnare da qui
            foreach (var app in apps.Where(a => a.Icon == null)) app.Icon = AppCatalog.LoadIcon(app);
            Dispatcher.BeginInvoke(() => _loading = false);
        })
        { IsBackground = true, Name = "Elenco app" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    /// <param name="keepSelection">La ricerca è la stessa: la voce scelta non cambia.</param>
    private void ApplyFilter(bool keepSelection = false)
    {
        object? selected = keepSelection ? Results.SelectedItem : null;
        int selectedIndex = keepSelection ? Results.SelectedIndex : 0;
        string query = SearchBox.Text.Trim();
        string? wallpapers = WallpaperQuery(SearchBox.Text);
        Wallpapers.Visibility = wallpapers != null ? Visibility.Visible : Visibility.Collapsed;
        Results.Visibility = wallpapers == null ? Visibility.Visible : Visibility.Collapsed;
        if (wallpapers != null)
        {
            EmptyMessage.Visibility = Visibility.Collapsed;
            Wallpapers.Open();
            Wallpapers.Filter(wallpapers);
            return;
        }
        Wallpapers.Close();

        IEnumerable<object> filtered = _apps;
        string? clips = ClipsQuery(SearchBox.Text);
        var copied = App.Instance.Clips?.Items ?? [];
        if (clips != null) filtered = clips.Length == 0 ? copied : copied.Where(c => c.Matches(clips));
        else if (query.StartsWith('>'))
        {
            string word = query[1..].TrimStart();
            filtered = Commands().Where(c => c.Keyword.StartsWith(word, StringComparison.CurrentCultureIgnoreCase) || (word.Length > 0 && Score(c.Name, word) > 0))
                .OrderByDescending(c => c.Keyword.StartsWith(word, StringComparison.CurrentCultureIgnoreCase))
                .Select(c => c.Keyword == _confirming ? c with { Name = c.Confirm! } : c);
        }
        else if (query.Length > 0)
        {
            // A parità di nome la finestra già aperta viene prima dell'app; quelle trovate solo dal titolo vanno in fondo
            filtered = _apps.Select(a => (item: (object)a, a.Name, score: 2 * Score(a.Name, query)))
                .Concat(_windows.Select(w => (window: w, name: AppFor(w)?.Name ?? w.Name)).Select(w => (item: (object)w.window, Name: w.name, score: ScoreOf(w.window, w.name, query))))
                .Where(x => x.score > 0)
                .OrderByDescending(x => x.score)
                .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(x => x.item is OpenWindow w ? new LauncherWindow(w, x.Name, IconOf(w)) : x.item);
            if (Config.Current.OwnFiles && Score(FilesCommand.Name, query) == 4) filtered = filtered.Prepend(Closes(FilesCommand));
            if (Calculator.Solve(query) is { } result) filtered = filtered.Prepend(new LauncherResult(result));
            filtered = filtered.Concat(FileRows());
        }

        var rows = filtered.ToList();
        Results.ItemsSource = rows;
        if (Results.Items.Count > 0)
        {
            // Se era la prima resta la prima, anche quando ne arrivano di migliori
            int same = selectedIndex > 0 ? rows.FindIndex(row => IsSame(row, selected)) : 0;
            Results.SelectedIndex = same >= 0 ? same : Math.Clamp(selectedIndex, 0, rows.Count - 1);
            Results.ScrollIntoView(Results.SelectedItem);
        }
        EmptyMessage.Text = clips != null && copied.Count == 0
            ? Lang.T("Qui compare ciò che copi", "What you copy appears here") : FileQuery() != null && FileNames.IsFirstRead ? Lang.T("Leggo i nomi dei file…", "Reading file names…")
            : Lang.T("Nessun risultato", "No results");
        EmptyMessage.Visibility = query.Length > 0 && Results.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static bool IsSame(object row, object? other) => (row, other) switch
    {
        (LauncherFile a, LauncherFile b) => a.Item.Path == b.Item.Path,
        (LauncherWindow a, LauncherWindow b) => a.Window.Handle == b.Window.Handle,
        _ => Equals(row, other),
    };

    private static int ScoreOf(OpenWindow window, string name, string query)
    {
        if (Score(name, query) is > 0 and var score) return 2 * score + 1;
        return query.Length > 1 && window.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase) ? 1 : 0;
    }

    /// <summary>L'app dell'elenco a cui appartiene la finestra: così hanno lo stesso nome e la stessa icona.</summary>
    private static AppEntry? AppFor(OpenWindow window) =>
        (window.Id.Length > 0 ? _apps.FirstOrDefault(a => a.ParsingName.Equals(window.Id, StringComparison.OrdinalIgnoreCase)) : null)
        ?? _apps.FirstOrDefault(a => a.Name.Equals(window.Name, StringComparison.CurrentCultureIgnoreCase));

    internal static ImageSource? IconOf(OpenWindow window)
    {
        if (AppFor(window)?.Icon is { } known) return known;
        if (!_otherIcons.TryGetValue(window.App, out var icon))
            _otherIcons[window.App] = icon = NativeWindows.PathOf(window.Handle) is { } path ? AppCatalog.LoadIcon(path) : null;
        return icon;
    }

    /// <summary>Punteggio semplice: inizio del nome > inizio di una parola > contenuto > iniziali.</summary>
    private static int Score(string name, string query)
    {
        const StringComparison cmp = StringComparison.CurrentCultureIgnoreCase;
        if (name.StartsWith(query, cmp)) return 4;
        if (name.Split(' ', '-', '.').Any(w => w.StartsWith(query, cmp))) return 3;
        if (name.Contains(query, cmp)) return 2;

        string initials = string.Concat(name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => w[0]));
        return initials.StartsWith(query, cmp) ? 1 : 0;
    }

    private void LaunchSelected()
    {
        switch (Results.SelectedItem)
        {
            case LauncherCommand command:
                Run(command);
                break;
            case AppEntry app:
                CloseRequested?.Invoke();
                AppCatalog.Launch(app);
                break;
            case LauncherWindow window:
                CloseRequested?.Invoke();
                App.Instance.WindowManager?.GoTo(window.Window.Handle);
                break;
            case LauncherResult result:
                Copy(result.Value);
                CloseRequested?.Invoke();
                break;
            case LauncherFile file when !_enterDown:
                _ = Open(file.Item, inFolder: Keyboard.Modifiers == ModifierKeys.Control);
                break;
            case LauncherMore when !_enterDown:
                _allFiles = true;
                ApplyFilter(keepSelection: true);
                break;
            case Clip clip when !_enterDown: // Invio ancora premuto dal comando che ha aperto l'elenco
                _ = Paste(clip);
                break;
        }
    }

    private async Task Paste(Clip clip)
    {
        if (_pasting) return;
        _pasting = true;
        try
        {
            IntPtr target = _target;
            bool copied = await ClipboardHistory.Copy(clip);
            CloseRequested?.Invoke();
            if (copied) await ClipboardHistory.PasteInto(target);
        }
        finally
        {
            _pasting = false;
        }
    }

    private static void Copy(string text)
    {
        try
        {
            Clipboard.SetDataObject(text, copy: true);
        }
        catch (System.Runtime.InteropServices.ExternalException ex)
        {
            App.Log("Risultato non copiato: un altro programma sta usando gli appunti", ex);
        }
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        (_confirming, _allFiles) = (null, false);
        Placeholder.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ApplyFilter();
        FindFiles();
    }

    private void View_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Wallpapers.IsOpen)
        {
            e.Handled = Wallpapers.OnKey(e.Key);
            return;
        }
        switch (e.Key)
        {
            case Key.Enter:
                LaunchSelected();
                _enterDown = true;
                break;
            case Key.Down: MoveSelection(+1); break;
            case Key.Up: MoveSelection(-1); break;
            // Toglie una voce, per esempio una password; se il cursore è in mezzo al testo serve a quello
            case Key.Delete when Results.SelectedItem is Clip clip && SearchBox.SelectionLength == 0 && SearchBox.CaretIndex == SearchBox.Text.Length:
                int index = Results.SelectedIndex;
                App.Instance.Clips?.Remove(clip);
                ApplyFilter();
                MoveSelection(index);
                break;
            default: return;
        }
        e.Handled = true;
    }

    private void View_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) _enterDown = false;
    }

    private void MoveSelection(int delta)
    {
        if (Results.Items.Count == 0) return;
        Results.SelectedIndex = Math.Clamp(Results.SelectedIndex + delta, 0, Results.Items.Count - 1);
        Results.ScrollIntoView(Results.SelectedItem);
    }

    private void Results_MouseUp(object sender, MouseButtonEventArgs e)
    {
        // Solo se il clic è su una voce, non sulla barra di scorrimento
        if (e.ChangedButton != MouseButton.Left || (e.OriginalSource as FrameworkElement)?.DataContext is not { } item || !Results.Items.Contains(item)) return;
        Results.SelectedItem = item; // le voci non prendono il focus, quindi il clic da solo non le sceglie
        LaunchSelected();
    }
}
