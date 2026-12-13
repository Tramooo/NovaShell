using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NovaShell.Services;

namespace NovaShell.Views;

public sealed class WallpaperItem(string path) : INotifyPropertyChanged
{
    public string Path { get; } = path;
    public string Name { get; } = System.IO.Path.GetFileNameWithoutExtension(path);

    private BitmapSource? _thumbnail;
    public BitmapSource? Thumbnail
    {
        get => _thumbnail;
        set
        {
            _thumbnail = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>Gli sfondi della cartella scelta, dentro al launcher. Scorrendoli la shell prova già i loro colori.</summary>
public partial class WallpaperPicker : UserControl
{
    private const int Columns = 3;

    private readonly DispatcherTimer _preview;
    private List<WallpaperItem> _items = [];
    private CancellationTokenSource? _loading;
    private string _query = "";
    private bool _chosen; // l'utente ne ha indicato uno: solo allora si provano i colori

    /// <summary>Uno sfondo è stato scelto.</summary>
    public event Action? Applied;

    private static WallpaperService? Service => App.Instance.Wallpaper;

    public bool IsOpen => _loading != null;

    public WallpaperPicker()
    {
        InitializeComponent();
        _preview = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) }; // scorrendo in fretta non si provano tutti
        _preview.Tick += (_, _) =>
        {
            _preview.Stop();
            if (Grid.SelectedItem is WallpaperItem { Thumbnail: { } image }) Service?.Preview(image);
        };
    }

    public void Open()
    {
        if (IsOpen) return;
        var loading = _loading = new CancellationTokenSource();
        _items = [];
        Empty.Text = "";
        string? current = Service?.CurrentPath;
        Task.Run(() =>
        {
            var items = WallpaperService.Available(current).Select(p => new WallpaperItem(p)).ToList();
            Dispatcher.BeginInvoke(() =>
            {
                if (loading.IsCancellationRequested) return;
                _items = items;
                Empty.Text = items.Count > 0 ? "" : Lang.T("Nessuna immagine in questa cartella. Puoi cambiarla in Impostazioni → Aspetto",
                                                          "No pictures in this folder. You can change it in Settings → Appearance");
                Filter(_query);
            });
            foreach (var item in items)
            {
                if (loading.IsCancellationRequested) return;
                try
                {
                    var image = ImageLoader.Load(item.Path, 256);
                    Dispatcher.BeginInvoke(DispatcherPriority.Background, () => item.Thumbnail = image);
                }
                catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException or ArgumentException
                                               or System.Runtime.InteropServices.COMException or FileFormatException or OverflowException)
                {
                    // non è un'immagine leggibile: resta il riquadro vuoto
                }
            }
        });
    }

    /// <summary>Libera le miniature e rimette i colori dello sfondo attuale.</summary>
    public void Close()
    {
        if (!IsOpen) return;
        _loading!.Cancel();
        _loading = null;
        _preview.Stop();
        _items = [];
        _chosen = false;
        Grid.ItemsSource = null;
        Service?.EndPreview();
    }

    public void Filter(string query)
    {
        _query = query;
        var shown = _items.Where(i => i.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToList();
        Grid.ItemsSource = shown;
        Grid.SelectedIndex = shown.Count > 0 ? 0 : -1;
        if (shown.Count > 0) Grid.ScrollIntoView(shown[0]);
        if (_items.Count > 0) Empty.Text = shown.Count > 0 ? "" : Lang.T("Nessuno sfondo trovato", "No wallpaper found");
    }

    /// <summary>Vero se il tasto è stato usato.</summary>
    public bool OnKey(Key key)
    {
        int delta = key switch { Key.Left => -1, Key.Right => 1, Key.Up => -Columns, Key.Down => Columns, _ => 0 };
        if (key == Key.Enter) Apply();
        else if (delta == 0) return false;
        else
        {
            int target = Grid.SelectedIndex + delta;
            if (target < 0 || target >= Grid.Items.Count) return true;
            _chosen = true;
            Grid.SelectedIndex = target;
            Grid.ScrollIntoView(Grid.SelectedItem);
        }
        return true;
    }

    private void Apply()
    {
        if (Grid.SelectedItem is not WallpaperItem item) return;
        _ = Service?.SetAsync(item.Path);
        Applied?.Invoke();
    }

    private void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_chosen) return;
        _preview.Stop();
        _preview.Start();
    }

    private void Grid_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || (e.OriginalSource as FrameworkElement)?.DataContext is not WallpaperItem item) return;
        Grid.SelectedItem = item; // il clic da solo non basta: per selezionare, WPF pretende il focus, che resta alla ricerca
        Apply();
    }
}
