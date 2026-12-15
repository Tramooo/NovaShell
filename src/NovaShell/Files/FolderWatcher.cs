using System.IO;

namespace NovaShell.Files;

/// <summary>Avvisa quando la cartella aperta cambia: una volta sola per ogni raffica di modifiche.</summary>
public sealed class FolderWatcher : IDisposable
{
    private readonly Timer _timer;
    private readonly int _delay;
    private FileSystemWatcher? _watcher;
    private volatile bool _disposed;
    private int _waiting;

    /// <param name="changed">Chiamata da un thread qualsiasi.</param>
    /// <param name="delay">Millisecondi tra la prima modifica e l'avviso: più lunghi per le cartelle grandi, che costa rileggere.</param>
    public FolderWatcher(string folder, Action changed, int delay)
    {
        _delay = delay;
        _timer = new Timer(_ =>
        {
            Interlocked.Exchange(ref _waiting, 0);
            if (!_disposed) changed();
        });
        // Su una cartella di rete anche mettersi in ascolto può bloccarsi
        Task.Run(() =>
        {
            try
            {
                var watcher = new FileSystemWatcher(folder)
                {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite | NotifyFilters.Attributes,
                };
                watcher.Created += (_, _) => Notice();
                watcher.Deleted += (_, _) => Notice();
                watcher.Renamed += (_, _) => Notice();
                watcher.Changed += (_, _) => Notice();
                watcher.Error += (_, _) => Notice(); // troppe modifiche insieme, o cartella sparita: rileggendola si scopre
                watcher.EnableRaisingEvents = true;
                _watcher = watcher;
                if (_disposed) watcher.Dispose();
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
            {
                // alcune cartelle di rete non avvisano: resta F5
            }
        });
    }

    private void Notice()
    {
        if (_disposed || Interlocked.Exchange(ref _waiting, 1) == 1) return;
        try
        {
            _timer.Change(_delay, Timeout.Infinite);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public void Dispose()
    {
        _disposed = true;
        var watcher = _watcher;
        if (watcher != null) Task.Run(watcher.Dispose);
        _timer.Dispose();
    }
}
