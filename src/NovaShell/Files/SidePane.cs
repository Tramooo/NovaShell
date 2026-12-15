using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NovaShell.Controls;
using NovaShell.Services;

namespace NovaShell.Files;

/// <summary>Preferiti e dischi. Una pastiglia scivola su quello aperto, come l'indicatore dei workspace.</summary>
internal sealed class SidePane : Grid
{
    private const double RowHeight = 38, DriveHeight = 52;

    private readonly FolderViews _views;
    private readonly StackPanel _places = new();
    private readonly StackPanel _drives = new();
    private readonly Border _pill = new() { CornerRadius = new CornerRadius(19), Height = RowHeight, VerticalAlignment = VerticalAlignment.Top, Opacity = 0 };
    private readonly TranslateTransform _pillPlace = new();
    private readonly List<(string path, TextBlock icon, TextBlock name)> _rows = new();
    private string _current = "";
    private int _marked = -1;

    public event Action<string>? Chosen;
    public event Action<string>? ChosenAside;
    public event Action<IReadOnlyList<string>, string, bool>? Dropped;

    public SidePane(FolderViews views)
    {
        _views = views;
        _pill.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        _pill.RenderTransform = _pillPlace;
        var places = new Grid { Children = { _pill, _places }, VerticalAlignment = VerticalAlignment.Top };
        var scroll = new ScrollViewer
        {
            Content = places, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Focusable = false, Background = Brushes.Transparent, AllowDrop = true,
        };
        // Una cartella lasciata sotto le voci diventa un preferito
        scroll.DragOver += (_, e) =>
        {
            e.Effects = FolderIn(e) == null ? DragDropEffects.None : e.AllowedEffects.HasFlag(DragDropEffects.Link) ? DragDropEffects.Link : DragDropEffects.Copy;
            e.Handled = true;
        };
        scroll.Drop += async (_, e) =>
        {
            e.Handled = true;
            e.Effects = DragDropEffects.None; // a chi ha dato la cartella non è successo niente
            if (FolderIn(e) is { } folder && await Task.Run(() => Directory.Exists(folder))) _views.AddFavourite(folder);
        };

        var bin = Row("", Lang.T("Cestino", "Recycle Bin"), out _, out _);
        bin.Click += (_, _) => Launcher.Open("shell:RecycleBinFolder");

        var bottom = new StackPanel { Children = { _drives, bin } };
        DockPanel.SetDock(bottom, Dock.Bottom);
        Children.Add(new DockPanel { Children = { bottom, scroll } });

        BuildPlaces();
        RefreshDrives();
        Loaded += (_, _) => _views.FavouritesChanged += BuildPlaces;
        Unloaded += (_, _) => _views.FavouritesChanged -= BuildPlaces;
    }

    private static string? FolderIn(DragEventArgs e) => e.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } files ? files[0] : null;

    private static Button Row(string glyph, string text, out TextBlock icon, out TextBlock name)
    {
        icon = Ui.Icon(glyph, 15);
        icon.Width = 20;
        icon.Margin = new Thickness(0, 0, 10, 0);
        name = Ui.Text(text);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        var content = new DockPanel { Children = { icon, name } };
        var button = Ui.Button(content, () => { });
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        button.Padding = new Thickness(13, 0, 10, 0);
        button.Height = RowHeight;
        button.Focusable = false;
        return button;
    }

    private static string GlyphOf(string path)
    {
        bool Is(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder) is { Length: > 0 } known && FolderViews.Same(known, path);
        if (FolderViews.Same(KnownFolder.Downloads, path)) return "";
        if (Is(Environment.SpecialFolder.DesktopDirectory)) return "";
        if (Is(Environment.SpecialFolder.MyDocuments)) return "";
        if (Is(Environment.SpecialFolder.MyPictures)) return "";
        if (Is(Environment.SpecialFolder.MyVideos)) return "";
        if (Is(Environment.SpecialFolder.MyMusic)) return "";
        return "";
    }

    /// <summary>Il nome che ha per chi usa il PC: «Download» anche se sul disco si chiama «Downloads».</summary>
    public static string NameOf(string path)
    {
        bool Is(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder) is { Length: > 0 } known && FolderViews.Same(known, path);
        if (FolderViews.Same(KnownFolder.Downloads, path)) return Lang.T("Download", "Downloads");
        if (Is(Environment.SpecialFolder.DesktopDirectory)) return "Desktop";
        if (Is(Environment.SpecialFolder.MyDocuments)) return Lang.T("Documenti", "Documents");
        if (Is(Environment.SpecialFolder.MyPictures)) return Lang.T("Immagini", "Pictures");
        if (Is(Environment.SpecialFolder.MyVideos)) return Lang.T("Video", "Videos");
        if (Is(Environment.SpecialFolder.MyMusic)) return Lang.T("Musica", "Music");
        return Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } name ? name : path.TrimEnd('\\');
    }

    private void BuildPlaces()
    {
        _places.Children.Clear();
        _rows.Clear();
        _marked = -1;
        foreach (string path in _views.Favourites)
        {
            var button = Row(GlyphOf(path), NameOf(path), out var icon, out var name);
            button.ToolTip = path;
            Behave(button, path);
            var menu = new ContextMenu();
            var remove = new MenuItem { Header = Lang.T("Togli dai preferiti", "Remove from favourites") };
            remove.Click += (_, _) => _views.RemoveFavourite(path);
            menu.Items.Add(remove);
            button.ContextMenu = menu;
            _places.Children.Add(button);
            _rows.Add((path, icon, name));
        }
        Mark(_current);
    }

    private void Behave(Button button, string path)
    {
        button.Click += (_, _) => Chosen?.Invoke(path);
        button.MouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) ChosenAside?.Invoke(path); };
        button.AllowDrop = true;
        // Lasciando dei file su una voce ci finiscono dentro
        button.DragOver += (_, e) =>
        {
            e.Effects = FileList.EffectFor(e, path);
            e.Handled = true;
            if (e.Effects != DragDropEffects.None) button.SetResourceReference(BackgroundProperty, "HoverBrush");
        };
        button.DragLeave += (_, _) => button.Background = Brushes.Transparent;
        button.Drop += (_, e) =>
        {
            button.Background = Brushes.Transparent;
            var effect = FileList.EffectFor(e, path);
            e.Handled = true;
            e.Effects = effect == DragDropEffects.None ? effect : DragDropEffects.Copy;
            if (effect != DragDropEffects.None) Dropped?.Invoke((string[])e.Data.GetData(DataFormats.FileDrop), path, effect == DragDropEffects.Move);
        };
    }

    /// <summary>La pastiglia va sul preferito aperto, o su quello che contiene la cartella aperta.</summary>
    public void Mark(string folder)
    {
        _current = folder;
        int best = -1;
        for (int i = 0; i < _rows.Count; i++)
        {
            string path = Path.TrimEndingDirectorySeparator(_rows[i].path);
            bool inside = FolderViews.Same(path, folder) || folder.StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase);
            if (inside && (best < 0 || path.Length > _rows[best].path.Length)) best = i;
        }
        if (best == _marked) return;
        if (best < 0) Motion.To(_pill, OpacityProperty, 0, 150);
        else
        {
            if (_marked < 0) Motion.Set(_pillPlace, TranslateTransform.YProperty, best * RowHeight);
            else Motion.To(_pillPlace, TranslateTransform.YProperty, best * RowHeight, 360, Motion.Pop);
            Motion.To(_pill, OpacityProperty, 1, 150);
        }
        for (int i = 0; i < _rows.Count; i++)
        {
            _rows[i].icon.SetResourceReference(TextBlock.ForegroundProperty, i == best ? "OnAccentBrush" : "AccentBrush");
            _rows[i].name.SetResourceReference(TextBlock.ForegroundProperty, i == best ? "OnAccentBrush" : "TextBrush");
            _rows[i].name.FontWeight = i == best ? FontWeights.SemiBold : FontWeights.Normal;
        }
        _marked = best;
    }

    private sealed record Drive(string Path, string Name, double Used, string Detail);

    /// <summary>Anche quando si collega o si toglie una chiavetta. Un disco di rete spento non deve far aspettare gli altri.</summary>
    public async void RefreshDrives()
    {
        var found = new List<Drive>();
        string[] roots;
        try
        {
            roots = await Task.Run(Directory.GetLogicalDrives);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }
        var reading = roots.Select(r => Task.Run(() => Read(r))).ToList();
        await Task.WhenAny(Task.WhenAll(reading), Task.Delay(1500));
        foreach (var task in reading)
            if (task.IsCompletedSuccessfully && task.Result is { } drive) found.Add(drive);

        _drives.Children.Clear();
        foreach (var drive in found)
        {
            var ring = new Ring { Width = 32, Height = 32, Stroke = 4, Margin = new Thickness(0, 0, 10, 0) };
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Trimmed(drive.Name, 12.5, "TextBrush"), Trimmed(drive.Detail, 11, "SubtleTextBrush") } };
            var button = Ui.Button(new DockPanel { Children = { ring, text } }, () => { });
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            button.Padding = new Thickness(8, 0, 8, 0);
            button.Height = DriveHeight;
            button.Focusable = false;
            Behave(button, drive.Path);
            _drives.Children.Add(button);
            if (Motion.Scale > 0) ring.AnimateTo(drive.Used);
            else ring.Value = drive.Used;
        }
    }

    private static TextBlock Trimmed(string text, double size, string brush)
    {
        var block = Ui.Text(text, size, brush);
        block.TextTrimming = TextTrimming.CharacterEllipsis;
        return block;
    }

    private static Drive? Read(string root)
    {
        try
        {
            var drive = new DriveInfo(root);
            if (!drive.IsReady) return null;
            string letter = root.TrimEnd('\\');
            string label = drive.VolumeLabel.Length > 0 ? drive.VolumeLabel : Lang.T("Disco", "Disk");
            return new Drive(root, $"{label} ({letter})", 1 - drive.TotalFreeSpace / (double)Math.Max(1, drive.TotalSize),
                Lang.T($"{FileIcons.SizeText(drive.TotalFreeSpace)} liberi", $"{FileIcons.SizeText(drive.TotalFreeSpace)} free"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null; // tolto proprio adesso
        }
    }
}
