using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using NovaShell.Services;

namespace NovaShell.Files;

/// <summary>Come si vede una cartella.</summary>
public sealed record FolderView(SortBy Sort = SortBy.Name, bool Descending = false, bool Tiles = false);

/// <summary>Viste e preferiti. Una vista vale dappertutto, tranne nelle cartelle in cui la si cambia.</summary>
public sealed class FolderViews
{
    private const int MostFolders = 2000;

    private sealed class Saved
    {
        public FolderView Default { get; set; } = new();
        /// <summary>Dalla meno alla più recente.</summary>
        public List<Own> Folders { get; set; } = new();
        public List<string>? Favourites { get; set; }
        public bool Preview { get; set; } = true;
        public double Width { get; set; } = 1040;
        public double Height { get; set; } = 660;
    }

    private sealed record Own(string Path, FolderView View);

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    private readonly string _file;
    private readonly Saved _saved;

    public FolderViews(string file)
    {
        _file = file;
        _saved = Load();
    }

    /// <summary>I preferiti sono cambiati, in questa finestra o in un'altra.</summary>
    public event Action? FavouritesChanged;

    public FolderView this[string folder] => Find(folder) is var i and >= 0 ? _saved.Folders[i].View : _saved.Default;

    private int Find(string folder) => _saved.Folders.FindIndex(f => Same(f.Path, folder));

    public static bool Same(string a, string b) =>
        Path.TrimEndingDirectorySeparator(a).Equals(Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);

    public void Set(string folder, FolderView view)
    {
        if (Find(folder) is var i and >= 0) _saved.Folders.RemoveAt(i);
        if (view != _saved.Default) _saved.Folders.Add(new Own(folder, view));
        if (_saved.Folders.Count > MostFolders) _saved.Folders.RemoveRange(0, _saved.Folders.Count - MostFolders);
        Save();
    }

    /// <summary>Questa vista dappertutto: le cartelle con una vista loro la perdono.</summary>
    public void UseEverywhere(FolderView view)
    {
        _saved.Default = view;
        _saved.Folders.Clear();
        Save();
    }

    /// <summary>Null finché non si toccano: allora sono quelli iniziali.</summary>
    public IReadOnlyList<string> Favourites => _saved.Favourites ??= StartingFavourites();

    public void AddFavourite(string folder, int at = int.MaxValue)
    {
        var list = (List<string>)Favourites;
        if (list.Any(f => Same(f, folder))) return;
        list.Insert(Math.Clamp(at, 0, list.Count), folder);
        Save();
        FavouritesChanged?.Invoke();
    }

    public void RemoveFavourite(string folder)
    {
        if (((List<string>)Favourites).RemoveAll(f => Same(f, folder)) == 0) return;
        Save();
        FavouritesChanged?.Invoke();
    }

    public bool Preview
    {
        get => _saved.Preview;
        set { _saved.Preview = value; Save(); }
    }

    public (double width, double height) Size
    {
        get => (_saved.Width, _saved.Height);
        set { (_saved.Width, _saved.Height) = value; Save(); }
    }

    private static List<string> StartingFavourites() => new[]
    {
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), KnownFolder.Downloads,
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
    }.Where(f => f.Length > 0).ToList();

    private Saved Load()
    {
        try
        {
            if (!File.Exists(_file)) return new Saved();
            var saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(_file), Json) ?? new Saved();
            saved.Default ??= new();
            saved.Folders = (saved.Folders ?? new()).Where(f => f is { Path.Length: > 0, View: not null }).ToList();
            saved.Favourites?.RemoveAll(string.IsNullOrWhiteSpace);
            saved.Width = Math.Clamp(saved.Width, 480, 4000);
            saved.Height = Math.Clamp(saved.Height, 320, 4000);
            return saved;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            App.Log("Viste dell'esplora file illeggibili: uso quelle iniziali e tengo il vecchio file accanto, con .errore", ex);
            try
            {
                File.Copy(_file, _file + ".errore", overwrite: true);
            }
            catch (Exception copy) when (copy is IOException or UnauthorizedAccessException)
            {
            }
            return new Saved();
        }
    }

    private void Save()
    {
        try
        {
            File.WriteAllText(_file + ".tmp", JsonSerializer.Serialize(_saved, Json));
            File.Move(_file + ".tmp", _file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Log("Viste dell'esplora file non salvate", ex);
        }
    }
}
