using System.IO;
using NovaShell.Services;

namespace NovaShell.Files;

// Il peso delle cartelle: di quelle scelte, o di tutte se l'elenco è in ordine di peso
public sealed partial class FilePane
{
    private readonly HashSet<string> _unweighable = new(StringComparer.OrdinalIgnoreCase); // quelle che danno errore non si ritentano all'infinito
    private CancellationTokenSource? _weighing, _weighingAll;
    private FolderSize? _weight; // di tutto ciò che è scelto, se c'è almeno una cartella
    private bool _counting;

    /// <summary>Il peso della scelta è cambiato: quanto finora, e se si sta ancora contando.</summary>
    public event Action<FolderSize, bool>? Weighed;

    /// <summary>L'ultimo peso contato, per chi apre l'anteprima adesso.</summary>
    public (FolderSize size, bool counting)? Weight => _weight == null ? null : (_weight, _counting);

    private async void WeighSelection()
    {
        _weighing?.Cancel();
        (_weight, _counting) = (null, false);
        var chosen = _list.Selection;
        var folders = chosen.Where(i => i.IsFolder && !i.IsOnlineOnly).Select(i => i.Path).ToList();
        if (folders.Count == 0) return;
        var weighing = _weighing = new CancellationTokenSource();
        var done = new FolderSize(chosen.Where(i => !i.IsFolder).Sum(i => i.Size), chosen.Count(i => !i.IsFolder), folders.Count > 1 ? folders.Count : 0);
        void Tell(FolderSize size, bool counting)
        {
            if (weighing != _weighing || weighing.IsCancellationRequested || _closed) return;
            (_weight, _counting) = (size, counting);
            Weighed?.Invoke(size, counting);
            ShowCount();
        }
        bool known = folders.All(f => FolderSizes.Known(f) != null);
        (_weight, _counting) = (done, !known);
        try
        {
            // Scorrendo le cartelle con le frecce non si comincia a pesarle tutte
            if (!known) await Task.Delay(250, weighing.Token);
            foreach (string folder in folders)
            {
                var before = done;
                try
                {
                    done = before + await FolderSizes.Weigh(folder, so => Dispatcher.BeginInvoke(() => Tell(before + so, counting: true)), weighing.Token);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    done = before with { Skipped = before.Skipped + 1 };
                }
            }
            // In coda dopo gli avanzamenti ancora in viaggio, che altrimenti arriverebbero per ultimi
            await Dispatcher.BeginInvoke(() => Tell(done, counting: false));
            if (!known && weighing == _weighing && _search == null && !_list.IsRenaming) await Rearrange(); // ora si vede anche nell'elenco
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>In ordine di peso servono tutte. Si mettono in fila man mano, senza aspettare l'ultima.</summary>
    private async void WeighAll()
    {
        if (CurrentView.Sort != SortBy.Size || _search != null || _closed)
        {
            _weighingAll?.Cancel();
            return;
        }
        if (_weighingAll is { IsCancellationRequested: false }) return; // sta già contando
        var missing = _all.Where(i => i.IsFolder && !i.IsOnlineOnly && !_unweighable.Contains(i.Path) && FolderSizes.Known(i.Path) == null).Select(i => i.Path).ToList();
        if (missing.Count == 0) return;
        var weighing = _weighingAll = CancellationTokenSource.CreateLinkedTokenSource(_load.Token);
        int done = 0;
        async Task One(string folder)
        {
            try
            {
                await FolderSizes.Weigh(folder, null, weighing.Token);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _unweighable.Add(folder);
            }
            done++;
        }
        try
        {
            var all = Task.WhenAll(missing.Select(One));
            while (await Task.WhenAny(all, Task.Delay(500, weighing.Token)) != all)
            {
                weighing.Token.ThrowIfCancellationRequested();
                if (!_list.IsRenaming) await Rearrange();
                SetStatus(Lang.T($"Peso le cartelle… {done} di {missing.Count}", $"Measuring folders… {done} of {missing.Count}"));
            }
            await all;
        }
        catch (OperationCanceledException)
        {
            weighing.Cancel();
            return;
        }
        weighing.Cancel(); // libera il posto: quelle arrivate nel frattempo le conta il giro dopo
        if (!_list.IsRenaming) await Rearrange();
    }

    /// <summary>Le cartelle in cui nel frattempo è cambiato qualcosa: il peso di prima non vale più.</summary>
    private static List<string> ChangedFolders(List<FileItem> before, List<FileItem> now)
    {
        var dates = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in before.Where(i => i.IsFolder)) dates[item.Path] = item.Modified;
        return now.Where(i => i.IsFolder && dates.TryGetValue(i.Path, out var date) && date != i.Modified).Select(i => i.Path).ToList();
    }
}
