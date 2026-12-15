using System.IO;
using System.IO.Enumeration;

namespace NovaShell.Files;

/// <summary>
/// I nomi dei file sui dischi del PC, per cercarli dal launcher. Solo in memoria, e senza Windows, programmi e dati delle app:
/// così sono pochi e si rileggono in fretta.
/// </summary>
public static class FileNames
{
    /// <param name="Total">Quanti ce ne sono in tutto: <paramref name="Items"/> può fermarsi prima.</param>
    public sealed record Found(string Query, IReadOnlyList<FileItem> Items, int Total);

    private readonly record struct Entry(string Folder, string Name, bool IsFolder, long Size, DateTime Modified, FileAttributes Attributes);

    public const int ShortestQuery = 2;

    /// <summary>Riaprendo il launcher di continuo non si rilegge ogni volta.</summary>
    private static readonly TimeSpan StaysFresh = TimeSpan.FromSeconds(30);

    // Nella radice di un disco: Windows e i programmi
    private static readonly HashSet<string> SkippedInRoot = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "Windows.old", "Program Files", "Program Files (x86)", "ProgramData", "PerfLogs", "Recovery", "XboxGames", "WindowsApps", "WpSystem", "WUDownloadCache",
    };

    // Ovunque: dati delle app (di solito nascosti, ma non su tutti i PC), giochi di Steam, e pezzi di programmi in lavorazione
    private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase) { "AppData", "steamapps", "node_modules", "__pycache__", "obj" };

    // Invio li avvierebbe: meglio mostrarne la cartella
    private static readonly HashSet<string> Runs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".scr", ".msi", ".msix", ".appx", ".bat", ".cmd", ".ps1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".hta", ".reg", ".jar", ".cpl", ".msc", ".pif", ".py", ".pyw",
    };

    private static readonly Lock _lock = new();
    private static Entry[]? _entries;
    private static DateTime _readAt;
    private static CancellationTokenSource? _reading;

    /// <summary>Se la prima lettura non è ancora finita.</summary>
    public static bool IsFirstRead
    {
        get { lock (_lock) return _entries == null && _reading != null; }
    }

    /// <summary>L'elenco è cambiato. Arriva dal thread di lettura.</summary>
    public static event Action? Changed;

    public static bool IsProgram(string path) => Runs.Contains(Path.GetExtension(path));

    /// <summary>Rilegge l'elenco in sottofondo, se è vecchio.</summary>
    public static void Refresh() => Refresh(() => DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.RootDirectory.FullName));

    internal static void Refresh(Func<IEnumerable<string>> roots)
    {
        CancellationTokenSource reading;
        lock (_lock)
        {
            if (_reading != null || (_entries != null && DateTime.UtcNow - _readAt < StaysFresh)) return;
            reading = _reading = new CancellationTokenSource();
        }
        var thread = new Thread(() =>
        {
            Entry[]? entries = null;
            try
            {
                entries = Read(roots(), reading.Token);
            }
            catch (OperationCanceledException)
            {
                // ricerca spenta nelle impostazioni
            }
            catch (Exception ex)
            {
                App.Log($"Elenco dei file non letto ({ex.GetType().Name})"); // il messaggio potrebbe contenere un percorso
            }
            lock (_lock)
            {
                if (_reading != reading) return;
                _reading = null;
                if (entries != null) (_entries, _readAt) = (entries, DateTime.UtcNow);
            }
            Changed?.Invoke();
        })
        { IsBackground = true, Name = "Elenco file", Priority = ThreadPriority.BelowNormal };
        thread.Start();
    }

    /// <summary>La ricerca è stata spenta: i nomi non servono più.</summary>
    public static void Forget()
    {
        lock (_lock)
        {
            _reading?.Cancel();
            (_reading, _entries) = (null, null);
        }
    }

    private static Entry[] Read(IEnumerable<string> roots, CancellationToken cancel)
    {
        var entries = new List<Entry>(_entries?.Length ?? 0);
        foreach (string root in roots)
        {
            try
            {
                using var walker = new Walker(root);
                while (walker.MoveNext())
                {
                    cancel.ThrowIfCancellationRequested();
                    entries.Add(walker.Current);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // disco tolto mentre si leggeva: restano gli altri
            }
        }
        return entries.ToArray();
    }

    private static string[] Words(string query) => query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static bool Matches(string name, string[] words)
    {
        foreach (string word in words)
            if (!name.Contains(word, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    /// <summary>Se il nome contiene tutte le parole, in qualunque ordine.</summary>
    public static bool Matches(string name, string query) => Matches(name, Words(query));

    /// <summary>Prima i nomi che iniziano con la ricerca, poi i modificati più di recente.</summary>
    public static Found Search(string query, int most, CancellationToken cancel = default)
    {
        Entry[] entries;
        lock (_lock) entries = _entries ?? [];
        var words = Words(query);
        if (words.Length == 0) return new Found(query, [], 0);

        var found = new List<(bool starts, int index)>();
        for (int i = 0; i < entries.Length; i++)
        {
            if ((i & 0xFFF) == 0) cancel.ThrowIfCancellationRequested();
            if (Matches(entries[i].Name, words)) found.Add((entries[i].Name.StartsWith(query, StringComparison.OrdinalIgnoreCase), i));
        }
        var items = found
            .OrderByDescending(f => f.starts)
            .ThenByDescending(f => entries[f.index].Modified)
            .Take(most)
            .Select(f => entries[f.index])
            .Select(e => new FileItem(Path.Join(e.Folder, e.Name), e.Name, e.IsFolder, e.Size, e.Modified, e.Attributes) { Place = e.Folder })
            .ToList();
        return new Found(query, items, found.Count);
    }

    private sealed class Walker(string root) : FileSystemEnumerator<Entry>(root, new EnumerationOptions
    {
        RecurseSubdirectories = true,
        AttributesToSkip = 0,
        IgnoreInaccessible = true,
        ReturnSpecialDirectories = false,
    })
    {
        private string _folder = ""; // le voci di una cartella arrivano di fila: una stringa sola per tutte

        private static bool Shows(ref FileSystemEntry entry)
        {
            if ((entry.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) return false;
            if (!entry.IsDirectory) return true;
            // Le cartelle che iniziano con un punto sono dati di programmi (.git, .nuget)
            if (entry.FileName.StartsWith('.')) return false;
            return !Skipped.GetAlternateLookup<ReadOnlySpan<char>>().Contains(entry.FileName)
                && (entry.Directory.Length != entry.RootDirectory.Length || !SkippedInRoot.GetAlternateLookup<ReadOnlySpan<char>>().Contains(entry.FileName));
        }

        protected override bool ShouldIncludeEntry(ref FileSystemEntry entry) => Shows(ref entry);

        // I collegamenti tra cartelle possono girare in tondo
        protected override bool ShouldRecurseIntoEntry(ref FileSystemEntry entry) =>
            Shows(ref entry) && (entry.Attributes & FileAttributes.ReparsePoint) == 0;

        protected override Entry TransformEntry(ref FileSystemEntry entry)
        {
            if (!entry.Directory.SequenceEqual(_folder)) _folder = entry.Directory.ToString();
            return new Entry(_folder, entry.FileName.ToString(), entry.IsDirectory, entry.IsDirectory ? 0 : entry.Length, entry.LastWriteTimeUtc.LocalDateTime, entry.Attributes);
        }

        protected override bool ContinueOnError(int error) => true;
    }
}
