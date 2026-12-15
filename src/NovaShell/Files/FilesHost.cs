using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using NovaShell.Services;

namespace NovaShell.Files;

/// <summary>
/// Il processo dell'esplora file. È separato da NovaShell perché i menu di Windows caricano componenti di altri programmi,
/// che possono guastarsi; e così le sue finestre entrano nei riquadri come quelle di qualunque altro programma.
/// Non scrive mai le impostazioni di NovaShell: le legge soltanto.
/// </summary>
internal sealed class FilesHost
{
    private static FilesHost? _current; // vive quanto il processo

    private readonly Application _app;
    private readonly Mutex _single;
    private readonly FolderViews _views = new(Path.Combine(App.DataFolder, "file.json"));
    private readonly WallpaperService _wallpaper = new(); // da lui vengono i colori
    private readonly List<FilesWindow> _windows = new();
    private readonly FileSystemWatcher _settings;
    private readonly DispatcherTimer _reload = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer _rest = new() { Interval = TimeSpan.FromSeconds(20) };
    private string _colors = "";
    private bool _leaving;

    /// <summary>C'è finché il processo è aperto: trovarlo alla partenza vuol dire che la volta prima è caduto.</summary>
    private static string OpenFile => Path.Combine(App.DataFolder, "esplora-file-aperto.txt");

    public static void Start(Application app)
    {
        var single = new Mutex(true, FilesClient.HostName, out bool first);
        if (!first)
        {
            app.Shutdown();
            return;
        }
        Directory.CreateDirectory(App.DataFolder);
        _current = new FilesHost(app, single);
    }

    private FilesHost(Application app, Mutex single)
    {
        (_app, _single) = (app, single);
        app.DispatcherUnhandledException += (_, e) =>
        {
            Note("Errore nell'esplora file", e.Exception);
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Note("Esplora file caduto", e.ExceptionObject as Exception);
        app.SessionEnding += (_, _) => File.Delete(OpenFile);
        if (File.Exists(OpenFile)) FilesClient.NoteFailure();
        else File.WriteAllText(OpenFile, "");

        _colors = Colors;
        _reload.Tick += (_, _) =>
        {
            _reload.Stop();
            Config.Reload();
            if (_colors == Colors) return;
            _colors = Colors;
            _wallpaper.ReapplyColors();
        };
        _settings = new FileSystemWatcher(App.DataFolder, "impostazioni.json") { EnableRaisingEvents = true };
        FileSystemEventHandler changed = (_, _) => app.Dispatcher.BeginInvoke(() =>
        {
            _reload.Stop();
            _reload.Start();
        });
        _settings.Changed += changed;
        _settings.Created += changed;
        _settings.Renamed += (s, e) => changed(s, e);
        _rest.Tick += (_, _) =>
        {
            _rest.Stop();
            Rest();
        };
        _ = Listen();
        _rest.Start();
    }

    private static string Colors => $"{Config.Current.AutoColor} {Config.Current.Hue}";

    /// <summary>Nel registro non devono finire nomi di file, che i messaggi di errore contengono.</summary>
    public static void Note(string what, Exception? ex) =>
        App.Log(ex == null ? what : $"{what}: {ex.GetType().Name} {ex.HResult:X8}{Environment.NewLine}{ex.StackTrace}");

    // ---------- Richieste ----------

    private async Task Listen()
    {
        while (true)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(FilesClient.PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync();
                _ = Answer(pipe);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                pipe?.Dispose();
                Note("Richiesta non ricevuta", ex);
                await Task.Delay(500);
            }
        }
    }

    private async Task Answer(NamedPipeServerStream pipe)
    {
        try
        {
            using (pipe)
            {
                using var limit = new CancellationTokenSource(2000);
                using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
                string[] request = (await reader.ReadLineAsync(limit.Token) ?? "").Split('\t');
                // Questa riga gira sul thread delle finestre: rispondere dimostra che non è bloccato.
                // Chi si è stancato di aspettare ha già aperto quello di Windows: aprirne un altro sarebbe di troppo
                if (!pipe.IsConnected) return;
                await pipe.WriteAsync("ok\n"u8.ToArray(), limit.Token);
                Do(request);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            // chi chiedeva se n'è andato
        }
    }

    private void Do(string[] request)
    {
        switch (request[0])
        {
            case "open":
                _leaving = false;
                OpenWindow(request.ElementAtOrDefault(1), request.ElementAtOrDefault(2));
                break;
            case "ready":
                _leaving = false;
                break;
            case "leave":
                _leaving = true;
                LeaveIfIdle();
                break;
        }
    }

    private void OpenWindow(string? folder, string? select = null)
    {
        _rest.Stop();
        var window = new FilesWindow(_views, path => OpenWindow(path));
        _windows.Add(window);
        window.Closed += (_, _) =>
        {
            _windows.Remove(window);
            if (_windows.Count > 0) return;
            FileIcons.Forget();
            _rest.Start();
            LeaveIfIdle();
        };
        window.Go(string.IsNullOrEmpty(folder) ? KnownFolder.Downloads : folder, select: string.IsNullOrEmpty(select) ? null : select);
        window.Show();
        window.Activate();
    }

    // ---------- Riposo e uscita ----------

    [DllImport("kernel32.dll")]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, nint least, nint most);

    /// <summary>Senza finestre restituisce la memoria: resta solo pronto a ripartire.</summary>
    private void Rest()
    {
        if (_windows.Count > 0) return;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        SetProcessWorkingSetSize(System.Diagnostics.Process.GetCurrentProcess().Handle, -1, -1);
    }

    private static bool NovaShellIsOpen
    {
        get
        {
            bool open = Mutex.TryOpenExisting(App.SingleInstanceName, out var mutex);
            mutex?.Dispose();
            return open;
        }
    }

    /// <summary>Senza NovaShell non serve restare pronti. Una copia in corso però va finita.</summary>
    private void LeaveIfIdle()
    {
        if (_windows.Count > 0 || (!_leaving && NovaShellIsOpen)) return;
        if (FileActions.Running > 0)
        {
            Later.Run(1000, LeaveIfIdle);
            return;
        }
        _settings.Dispose();
        _wallpaper.Dispose();
        File.Delete(OpenFile);
        GC.KeepAlive(_single);
        _app.Shutdown();
    }
}
