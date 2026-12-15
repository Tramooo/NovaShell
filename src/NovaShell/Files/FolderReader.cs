using System.Diagnostics;
using System.IO;
using System.IO.Enumeration;

namespace NovaShell.Files;

/// <summary>
/// Legge cartelle fuori dal thread della finestra, un blocco alla volta. Una cartella di rete spenta può tenere fermo
/// il suo thread per un minuto: chi aspetta se ne va con l'annullamento, e il thread finisce da solo quando Windows risponde.
/// </summary>
public static class FolderReader
{
    private const int FirstBlock = 200, Block = 2000;
    private static readonly TimeSpan LongestWait = TimeSpan.FromMilliseconds(150);

    /// <summary>Una cartella sola.</summary>
    /// <param name="found">Chiamata dal thread di lettura.</param>
    public static Task Read(string folder, bool hidden, Action<List<FileItem>> found, CancellationToken cancel) =>
        Run(() => new Walker(folder, hidden, null), found, cancel);

    /// <summary>Cerca nel nome anche nelle sottocartelle. Restituisce quante cartelle non si sono potute leggere.</summary>
    public static async Task<int> Search(string folder, string text, bool hidden, Action<List<FileItem>> found, CancellationToken cancel)
    {
        Walker? walker = null;
        await Run(() => walker = new Walker(folder, hidden, text), found, cancel);
        return walker?.Skipped ?? 0;
    }

    private static Task Run(Func<Walker> create, Action<List<FileItem>> found, CancellationToken cancel)
    {
        var work = Task.Factory.StartNew(() =>
        {
            using var walker = create();
            var block = new List<FileItem>();
            int size = FirstBlock;
            var waited = Stopwatch.StartNew();
            while (walker.MoveNext())
            {
                cancel.ThrowIfCancellationRequested();
                if (walker.Current is { } item) block.Add(item);
                if (block.Count == 0 || (block.Count < size && waited.Elapsed < LongestWait)) continue;
                found(block);
                (block, size) = (new List<FileItem>(), Block);
                waited.Restart();
            }
            cancel.ThrowIfCancellationRequested();
            if (block.Count > 0) found(block);
        }, cancel, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        _ = work.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted); // chi ha rinunciato non la guarda più
        return work.WaitAsync(cancel);
    }

    private sealed class Walker(string root, bool hidden, string? text) : FileSystemEnumerator<FileItem?>(root, new EnumerationOptions
    {
        RecurseSubdirectories = text != null,
        AttributesToSkip = 0,
        IgnoreInaccessible = text != null,
        ReturnSpecialDirectories = false,
    })
    {
        private readonly string _root = Path.TrimEndingDirectorySeparator(root);

        public int Skipped { get; private set; }

        // I file nascosti "di sistema" (desktop.ini, $Recycle.Bin) restano fuori anche quando si mostrano i nascosti
        private bool Shows(FileAttributes attributes) =>
            (attributes & FileAttributes.Hidden) == 0 || (hidden && (attributes & FileAttributes.System) == 0);

        protected override bool ShouldIncludeEntry(ref FileSystemEntry entry) => Shows(entry.Attributes);

        // Trasformato anche se non corrisponde: così la ricerca si può interrompere pure quando non trova niente
        protected override FileItem? TransformEntry(ref FileSystemEntry entry)
        {
            if (text != null && !entry.FileName.Contains(text, StringComparison.CurrentCultureIgnoreCase)) return null;
            string path = entry.ToFullPath();
            return new FileItem(path, entry.FileName.ToString(), entry.IsDirectory, entry.IsDirectory ? 0 : entry.Length,
                entry.LastWriteTimeUtc.LocalDateTime, entry.Attributes)
            {
                Place = text == null ? "" : entry.Directory.Length > _root.Length ? entry.Directory[_root.Length..].TrimStart('\\').ToString() : "",
            };
        }

        // I collegamenti tra cartelle possono girare in tondo
        protected override bool ShouldRecurseIntoEntry(ref FileSystemEntry entry) =>
            Shows(entry.Attributes) && (entry.Attributes & FileAttributes.ReparsePoint) == 0;

        protected override bool ContinueOnError(int error)
        {
            if (text == null) return false;
            Skipped++;
            return true;
        }
    }
}
