using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Enumeration;

namespace NovaShell.Files;

/// <summary>Quanto pesa una cartella con tutto ciò che contiene.</summary>
/// <param name="Skipped">Cartelle che non si sono potute leggere.</param>
public sealed record FolderSize(long Bytes, int Files, int Folders, int Skipped = 0)
{
    public static FolderSize operator +(FolderSize a, FolderSize b) => new(a.Bytes + b.Bytes, a.Files + b.Files, a.Folders + b.Folders, a.Skipped + b.Skipped);
}

/// <summary>
/// Pesa le cartelle solo quando serve: Windows non conosce il totale e bisogna guardare ogni file.
/// I risultati restano un po' in memoria, perché tornando indietro non si ricominci da capo.
/// </summary>
public static class FolderSizes
{
    private const int MostKept = 2000;
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(2), Step = TimeSpan.FromMilliseconds(150);

    private static readonly ConcurrentDictionary<string, (FolderSize size, long at)> _known = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim _turn = new(2); // di più farebbe solo correre avanti e indietro il disco

    public static FolderSize? Known(string folder) =>
        _known.TryGetValue(folder, out var known) && Stopwatch.GetElapsedTime(known.at) < Fresh ? known.size : null;

    /// <summary>Dopo una modifica vanno ripesate la cartella toccata e quelle che la contengono.</summary>
    public static void Forget(string path)
    {
        foreach (string folder in _known.Keys)
            if (FolderViews.Same(folder, path) || path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + "\\", StringComparison.OrdinalIgnoreCase)) _known.TryRemove(folder, out _);
    }

    /// <summary>Tutto ciò che sta in questa cartella è da ripesare: Windows non sempre avvisa quando cambia qualcosa più in fondo.</summary>
    public static void ForgetInside(string folder)
    {
        string inside = Path.TrimEndingDirectorySeparator(folder) + "\\";
        foreach (string known in _known.Keys)
            if (known.StartsWith(inside, StringComparison.OrdinalIgnoreCase)) _known.TryRemove(known, out _);
    }

    /// <param name="progress">Il peso contato fin lì; chiamata dal thread che conta.</param>
    public static async Task<FolderSize> Weigh(string folder, Action<FolderSize>? progress, CancellationToken cancel)
    {
        if (Known(folder) is { } known) return known;
        await _turn.WaitAsync(cancel);
        var work = Task.Factory.StartNew(() =>
        {
            try
            {
                return Count(folder, progress, cancel);
            }
            finally
            {
                _turn.Release();
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        _ = work.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        var size = await work.WaitAsync(cancel);
        if (_known.Count >= MostKept) _known.Clear();
        _known[folder] = (size, Stopwatch.GetTimestamp());
        return size;
    }

    private static FolderSize Count(string folder, Action<FolderSize>? progress, CancellationToken cancel)
    {
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException(folder);
        Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
        using var walker = new Walker(folder);
        long bytes = 0, last = Stopwatch.GetTimestamp();
        int files = 0, folders = 0;
        while (walker.MoveNext())
        {
            cancel.ThrowIfCancellationRequested();
            if (walker.Current < 0) folders++;
            else
            {
                files++;
                bytes += walker.Current;
            }
            if (progress == null || Stopwatch.GetElapsedTime(last) < Step) continue;
            last = Stopwatch.GetTimestamp();
            progress(new FolderSize(bytes, files, folders, walker.Skipped));
        }
        if (files + folders == 0 && walker.Skipped > 0) throw new UnauthorizedAccessException(folder); // non è vuota: non si può guardare
        return new FolderSize(bytes, files, folders, walker.Skipped);
    }

    /// <summary>Di ogni file il peso, di ogni cartella -1. Conta anche i nascosti: occupano posto lo stesso.</summary>
    private sealed class Walker(string root) : FileSystemEnumerator<long>(root, new EnumerationOptions
    {
        RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = true, ReturnSpecialDirectories = false,
    })
    {
        public int Skipped { get; private set; }

        protected override long TransformEntry(ref FileSystemEntry entry) => entry.IsDirectory ? -1 : entry.Length;

        // Ciò che sta dietro un collegamento pesa da un'altra parte, e potrebbe girare in tondo
        protected override bool ShouldRecurseIntoEntry(ref FileSystemEntry entry) => (entry.Attributes & FileAttributes.ReparsePoint) == 0;

        protected override bool ContinueOnError(int error)
        {
            Skipped++;
            return true;
        }
    }
}
