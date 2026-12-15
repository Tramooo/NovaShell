using System.IO;
using System.Runtime.InteropServices;
using NovaShell.Services;

namespace NovaShell.Files;

/// <summary>Com'è andata un'operazione.</summary>
/// <param name="Created">I file nati o arrivati, per selezionarli.</param>
/// <param name="Error">Da mostrare; null se è andata bene o se l'ha fermata l'utente.</param>
public sealed record Outcome(IReadOnlyList<string> Created, string? Error = null);

/// <summary>
/// Copia, sposta, elimina e rinomina con il motore di Windows: avanzamento, domande sui doppi e Cestino sono i suoi.
/// Windows non presta agli altri il suo Annulla, quindi qui si ricorda cosa è cambiato e lo si rifà al contrario. Non sovrascrive mai.
/// </summary>
public sealed class FileActions(IntPtr owner)
{
    private const uint AllowUndo = 0x40, NoConfirmation = 0x10, NoConfirmNewFolder = 0x200, RenameOnCollision = 0x8,
                       WarnIfPermanent = 0x4000, ShowElevation = 0x40000, RecycleOnDelete = 0x80000;
    private const int Cancelled = unchecked((int)0x800704C7), ShellCancelled = unchecked((int)0x80270000);
    private const int MostUndo = 50, LargestChecked = 20000;

    private enum Kind { Moved, Created, Recycled }

    /// <param name="Mark">Com'era appena creato: se è cambiato, annullando non lo si tocca.</param>
    private sealed record Change(Kind Kind, string From, string To, string? Mark = null);

    private readonly List<List<Change>> _undo = new();

    public bool CanUndo => _undo.Count > 0;

    /// <summary>Copie e spostamenti ancora in corso, in tutte le finestre: finché ce ne sono il processo non si chiude.</summary>
    public static int Running => _allRunning;
    private static int _allRunning;

    public Task<Outcome> Copy(IReadOnlyList<string> paths, string folder) => Transfer(paths, folder, move: false);
    public Task<Outcome> Move(IReadOnlyList<string> paths, string folder) => Transfer(paths, folder, move: true);

    private Task<Outcome> Transfer(IReadOnlyList<string> paths, string folder, bool move)
    {
        // Spostare dov'è già non è niente; copiare lì accanto crea «nome - Copia»
        bool same = paths.All(p => FolderViews.Same(Path.GetDirectoryName(p) ?? "", folder));
        if (move && same) return Task.FromResult(new Outcome([]));
        return Do(AllowUndo | NoConfirmNewFolder | ShowElevation | (same ? RenameOnCollision : 0), paths, folder, operation =>
        {
            var target = ShellItems.Of(folder);
            foreach (string path in paths)
            {
                if (move) operation.MoveItem(ShellItems.Of(path), target, null, null);
                else operation.CopyItem(ShellItems.Of(path), target, null, null);
            }
        });
    }

    /// <param name="permanently">Senza Cestino: Windows chiede conferma.</param>
    public Task<Outcome> Delete(IReadOnlyList<string> paths, bool permanently) =>
        Do(permanently ? ShowElevation : AllowUndo | NoConfirmation | WarnIfPermanent | RecycleOnDelete | ShowElevation, paths, null, operation =>
        {
            foreach (string path in paths) operation.DeleteItem(ShellItems.Of(path), null);
        });

    public Task<Outcome> Rename(string path, string name) =>
        Do(AllowUndo | ShowElevation, [path], null, operation => operation.RenameItem(ShellItems.Of(path), name, null));

    public Task<Outcome> NewFolder(string folder) => New(folder, Lang.T("Nuova cartella", "New folder"), FileAttributes.Directory);
    public Task<Outcome> NewTextFile(string folder) => New(folder, Lang.T("Nuovo file di testo.txt", "New text file.txt"), FileAttributes.Normal);

    private Task<Outcome> New(string folder, string name, FileAttributes attributes) =>
        Do(AllowUndo | ShowElevation, [], folder, operation =>
            operation.NewItem(ShellItems.Of(folder), (uint)attributes, FreeName(folder, name), null, null));

    private static string FreeName(string folder, string name)
    {
        string stem = Path.GetFileNameWithoutExtension(name), extension = Path.GetExtension(name), free = name;
        for (int i = 2; Path.Exists(Path.Combine(folder, free)); i++) free = $"{stem} ({i}){extension}";
        return free;
    }

    private Task<Outcome> Do(uint flags, IReadOnlyList<string> sources, string? folder, Action<IFileOperation> fill) => OnOwnThread(() =>
    {
        // Ciò che c'era già a destinazione non è nostro: annullando deve restare
        var already = folder == null ? [] : sources.Select(s => Path.Combine(folder, Path.GetFileName(s))).Where(Path.Exists)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sink = new Sink(sources, already);
        string? error = Perform(flags, fill, sink);
        Remember(sink.Changes.Select(c => c.Kind == Kind.Created ? c with { Mark = MarkOf(c.To) } : c).ToList());
        return new Outcome(sink.Arrived, error);
    });

    private string? Perform(uint flags, Action<IFileOperation> fill, Sink sink)
    {
        var operation = ShellItems.NewOperation();
        operation.SetOperationFlags(flags);
        operation.SetOwnerWindow(owner);
        operation.Advise(sink, out uint cookie);
        fill(operation);
        int result = operation.PerformOperations();
        operation.Unadvise(cookie);
        operation.GetAnyOperationsAborted(out bool aborted);
        if (result >= 0) result = sink.Failure;
        if (result >= 0 || aborted || result is Cancelled or ShellCancelled) return null;
        return Marshal.GetExceptionForHR(result)?.Message ?? $"0x{result:X8}";
    }

    private void Remember(List<Change> changes)
    {
        if (changes.Count == 0) return;
        lock (_undo)
        {
            _undo.Add(changes);
            if (_undo.Count > MostUndo) _undo.RemoveAt(0);
        }
    }

    /// <summary>Rifà al contrario l'ultima operazione.</summary>
    public Task<Outcome> Undo()
    {
        List<Change> last;
        lock (_undo)
        {
            if (_undo.Count == 0) return Task.FromResult(new Outcome([]));
            last = _undo[^1];
            _undo.RemoveAt(_undo.Count - 1);
        }
        return OnOwnThread(() =>
        {
            var back = last.Where(c => c.Kind != Kind.Created).ToList();
            var occupied = back.FirstOrDefault(c => Path.Exists(c.From) && !c.From.Equals(c.To, StringComparison.OrdinalIgnoreCase));
            if (occupied != null)
                return new Outcome([], Lang.T($"Non annullato: «{Path.GetFileName(occupied.From)}» c'è già", $"Not undone: “{Path.GetFileName(occupied.From)}” already exists"));
            if (back.Any(c => !Path.Exists(c.To)))
                return new Outcome([], Lang.T("Non annullato: i file sono stati spostati o eliminati", "Not undone: the files have been moved or deleted"));

            var created = last.Where(c => c.Kind == Kind.Created && Path.Exists(c.To)).ToList();
            var untouched = created.Where(c => c.Mark != null && c.Mark == MarkOf(c.To)).ToList();
            var sink = new Sink(back.Select(c => c.To).ToList(), []);
            string? error = null;
            if (back.Count + untouched.Count > 0)
                error = Perform(AllowUndo | NoConfirmNewFolder | WarnIfPermanent | RecycleOnDelete | ShowElevation, operation =>
                {
                    foreach (var change in back)
                        operation.MoveItem(ShellItems.Of(change.To), ShellItems.Of(Path.GetDirectoryName(change.From)!), Path.GetFileName(change.From), null);
                    foreach (var change in untouched) operation.DeleteItem(ShellItems.Of(change.To), null);
                }, sink);
            foreach (var change in back.Where(c => c.Kind == Kind.Recycled && Path.Exists(c.From))) ForgetRecycled(change.To);
            if (error == null && untouched.Count < created.Count)
                error = Lang.T("I file modificati dopo la copia sono rimasti", "Files changed after copying were kept");
            return new Outcome(back.Select(c => c.From).Where(Path.Exists).ToList(), error);
        });
    }

    /// <summary>Nel Cestino ogni file «$R…» ha accanto un «$I…» con nome e data d'origine: ripristinato il primo, il secondo non serve più.</summary>
    private static void ForgetRecycled(string recycled)
    {
        string name = Path.GetFileName(recycled);
        if (!name.StartsWith("$R", StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            File.Delete(Path.Combine(Path.GetDirectoryName(recycled)!, "$I" + name[2..]));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Windows ignora le voci senza il loro file
        }
    }

    /// <summary>Impronta di un file o di una cartella: quanti, quanto grandi, quando modificati. Null se è troppo grande per saperlo in fretta.</summary>
    private static string? MarkOf(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (file.Exists) return $"{file.Length} {file.LastWriteTimeUtc.Ticks}";
            long size = 0, latest = 0;
            int count = 0;
            foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
            {
                if (++count > LargestChecked) return null;
                if (entry is FileInfo f) size += f.Length;
                latest = Math.Max(latest, entry.LastWriteTimeUtc.Ticks);
            }
            return $"{count} {size} {latest}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Un thread per operazione, come vuole Windows: la finestra resta libera e più copie possono andare insieme.</summary>
    private Task<Outcome> OnOwnThread(Func<Outcome> work)
    {
        var done = new TaskCompletionSource<Outcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        Interlocked.Increment(ref _allRunning);
        var thread = new Thread(() =>
        {
            Outcome outcome;
            try
            {
                outcome = work();
            }
            catch (Exception ex)
            {
                outcome = new Outcome([], ex.Message);
            }
            Interlocked.Decrement(ref _allRunning);
            done.SetResult(outcome);
        }) { Name = "Operazione sui file" }; // non in sottofondo: uscendo, una copia arriva in fondo
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    /// <summary>Ascolta cosa succede davvero. Windows avvisa anche per ciò che sta dentro le cartelle: contano solo le voci chieste.</summary>
    private sealed class Sink(IReadOnlyList<string> sources, HashSet<string> already) : IFileOperationProgressSink
    {
        private readonly HashSet<string> _sources = new(sources, StringComparer.OrdinalIgnoreCase);

        public List<Change> Changes { get; } = new();
        public List<string> Arrived { get; } = new();
        /// <summary>Il primo errore su un singolo file: l'operazione intera può risultare riuscita lo stesso.</summary>
        public int Failure { get; private set; }

        private void Add(Kind kind, IShellItem item, int result, IShellItem? created)
        {
            if (result < 0)
            {
                if (Failure == 0) Failure = result;
                return;
            }
            string? from = ShellItems.PathOf(item);
            if (from == null || !_sources.Contains(from)) return;
            string? to = ShellItems.PathOf(created);
            if (to == null) return; // eliminato per sempre, o saltato
            if (kind != Kind.Recycled) Arrived.Add(to);
            bool existed = already.Contains(to);
            if (existed && (kind == Kind.Created || Directory.Exists(to))) return;
            Changes.Add(new Change(kind, from, to));
        }

        public int PostRenameItem(uint flags, IShellItem item, string? name, int result, IShellItem? created)
        {
            // Dopo la rinomina «item» può già avere il nome nuovo: quello vecchio è l'unico chiesto
            if (result < 0) Failure = result;
            else if (ShellItems.PathOf(created) is { } to && _sources.Count == 1)
            {
                Arrived.Add(to);
                Changes.Add(new Change(Kind.Moved, _sources.First(), to));
            }
            return 0;
        }

        public int PostMoveItem(uint flags, IShellItem item, IShellItem folder, string? name, int result, IShellItem? created)
        {
            Add(Kind.Moved, item, result, created);
            return 0;
        }

        public int PostCopyItem(uint flags, IShellItem item, IShellItem folder, string? name, int result, IShellItem? created)
        {
            Add(Kind.Created, item, result, created);
            return 0;
        }

        public int PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? created)
        {
            Add(Kind.Recycled, item, result, created);
            return 0;
        }

        public int PostNewItem(uint flags, IShellItem folder, string? name, string? template, uint attributes, int result, IShellItem? created)
        {
            if (result < 0) Failure = result;
            else if (ShellItems.PathOf(created) is { } to)
            {
                Arrived.Add(to);
                Changes.Add(new Change(Kind.Created, "", to));
            }
            return 0;
        }

        public int StartOperations() => 0;
        public int FinishOperations(int result) => 0;
        public int PreRenameItem(uint flags, IShellItem item, string? name) => 0;
        public int PreMoveItem(uint flags, IShellItem item, IShellItem folder, string? name) => 0;
        public int PreCopyItem(uint flags, IShellItem item, IShellItem folder, string? name) => 0;
        public int PreDeleteItem(uint flags, IShellItem item) => 0;
        public int PreNewItem(uint flags, IShellItem folder, string? name) => 0;
        public int UpdateProgress(uint total, uint done) => 0;
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }
}
