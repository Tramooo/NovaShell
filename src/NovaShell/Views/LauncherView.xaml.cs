using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using NovaShell.Services;

namespace NovaShell.Views;

/// <summary>Un comando del launcher: si cercano scrivendo ">".</summary>
public sealed record LauncherCommand(string Glyph, string Name, string Keyword, Action Run);

public partial class LauncherView : UserControl, IDrawerContent
{
    // In comune tra gli schermi: l'elenco è lo stesso
    private static List<AppEntry> _apps = new();
    private static bool _loading;

    private readonly LauncherCommand[] _commands;

    private static string WallpaperWord => Lang.T("sfondi", "wallpaper");

    public event Action? CloseRequested;

    public LauncherView()
    {
        InitializeComponent();
        Wallpapers.Applied += () => CloseRequested?.Invoke();
        _commands =
        [
            new("\uEB9F", Lang.T("Cambia sfondo", "Change wallpaper"), WallpaperWord, ShowWallpapers),
            new("\uE713", Lang.T("Impostazioni di NovaShell", "NovaShell settings"), Lang.T("impostazioni", "settings"), () =>
            {
                CloseRequested?.Invoke();
                App.Instance.ShowSettings();
            }),
        ];
        LoadApps(); // subito, così la prima apertura è già pronta
    }

    public void OnOpened()
    {
        SearchBox.Text = string.Empty;
        ApplyFilter();
        // La finestra diventa attiva subito dopo: il focus va chiesto a quel punto
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => SearchBox.Focus());
        LoadApps();
    }

    public void OnClosed() => Wallpapers.Close();

    // ---------- Comandi ----------

    private void ShowWallpapers()
    {
        SearchBox.Text = $">{WallpaperWord} ";
        SearchBox.CaretIndex = SearchBox.Text.Length;
    }

    private void Wallpapers_Click(object sender, RoutedEventArgs e)
    {
        if (Wallpapers.IsOpen) SearchBox.Text = "";
        else ShowWallpapers();
        SearchBox.Focus();
    }

    /// <summary>Quello che segue ">sfondi" o ">wallpaper", in qualunque lingua sia l'interfaccia; null se è un'altra ricerca.</summary>
    private static string? WallpaperQuery(string text)
    {
        var words = text.StartsWith('>') ? text[1..].TrimStart().Split(' ', 2) : [];
        return words.Length > 0 && words[0].ToLowerInvariant() is "sfondi" or "sfondo" or "wallpaper" or "wallpapers"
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

    private void ApplyFilter()
    {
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
        if (query.StartsWith('>'))
        {
            string word = query[1..].TrimStart();
            filtered = _commands.Where(c => c.Keyword.StartsWith(word, StringComparison.CurrentCultureIgnoreCase) || (word.Length > 0 && Score(c.Name, word) > 0));
        }
        else if (query.Length > 0)
        {
            filtered = _apps
                .Select(a => (app: a, score: Score(a.Name, query)))
                .Where(x => x.score > 0)
                .OrderByDescending(x => x.score)
                .ThenBy(x => x.app.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(x => x.app);
        }

        Results.ItemsSource = filtered.ToList();
        if (Results.Items.Count > 0)
        {
            Results.SelectedIndex = 0;
            Results.ScrollIntoView(Results.Items[0]);
        }
        EmptyMessage.Visibility = query.Length > 0 && Results.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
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
        if (Results.SelectedItem is LauncherCommand command) command.Run();
        if (Results.SelectedItem is not AppEntry app) return;
        CloseRequested?.Invoke();
        AppCatalog.Launch(app);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        Placeholder.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ApplyFilter();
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
            case Key.Enter: LaunchSelected(); break;
            case Key.Down: MoveSelection(+1); break;
            case Key.Up: MoveSelection(-1); break;
            default: return;
        }
        e.Handled = true;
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
        if (e.ChangedButton == MouseButton.Left
            && (e.OriginalSource as FrameworkElement)?.DataContext is AppEntry or LauncherCommand) LaunchSelected();
    }
}
