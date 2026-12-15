using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Threading;

namespace NovaShell.Services;

[JsonConverter(typeof(JsonStringEnumConverter<ClockPlace>))]
public enum ClockPlace { Center, BottomRight, TopRight, BottomLeft }

/// <summary>Spirale; una finestra grande con le altre in pila accanto; tutte in fila, uguali.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TileLayout>))]
public enum TileLayout { Spiral, Main, Columns }

[JsonConverter(typeof(JsonStringEnumConverter<GameStatsMode>))]
public enum GameStatsMode { Full, Fps, Off }

[JsonConverter(typeof(JsonStringEnumConverter<GameStatsPlace>))]
public enum GameStatsPlace { Left, Center, Right }

/// <summary>Cosa fare quando si apre una finestra di un certo programma.</summary>
public sealed class AppRule
{
    /// <summary>Nome del processo, senza ".exe", o identificativo di un'app dello Store.</summary>
    public string App { get; set; } = "";
    /// <summary>Come mostrarlo nelle impostazioni.</summary>
    public string Name { get; set; } = "";
    /// <summary>Non entra nei riquadri.</summary>
    public bool Floating { get; set; }
    /// <summary>Si apre nel workspace a scomparsa; gli altri posti non contano.</summary>
    public bool Aside { get; set; }
    /// <summary>Da 1 a 9; 0 per quello in uso.</summary>
    public int Workspace { get; set; }
    /// <summary>Nome dello schermo per Windows; vuoto per quello su cui si apre.</summary>
    public string Screen { get; set; } = "";
}

/// <summary>Preferenze dell'utente, salvate in %LOCALAPPDATA%\NovaShell\impostazioni.json.</summary>
public sealed class Config
{
    /// <summary>L'utente ha letto cosa cambia e ha accettato.</summary>
    public bool Welcomed { get; set; }

    /// <summary>"it", "en" o vuoto per seguire Windows.</summary>
    public string Language { get; set; } = "";

    // Aspetto
    public bool AutoColor { get; set; } = true;
    public double Hue { get; set; } = 290;
    public bool SyncWindows { get; set; } = true;
    public double FrameThickness { get; set; } = 10;
    public double CornerRadius { get; set; } = 22;
    public double AnimationScale { get; set; } = 1;
    public bool HideDesktopIcons { get; set; }
    /// <summary>Da dove il launcher prende gli sfondi; vuoto per la cartella Immagini e quelli di Windows.</summary>
    public string WallpaperFolder { get; set; } = "";
    public bool DesktopClock { get; set; } = true;
    public ClockPlace ClockPlace { get; set; } = ClockPlace.BottomRight;

    // Finestre
    public bool Tiling { get; set; } = true;
    /// <summary>Per i workspace in cui non se n'è scelta un'altra con la scorciatoia.</summary>
    public TileLayout Layout { get; set; }
    public double Gap { get; set; } = 10;
    public bool ActiveBorder { get; set; } = true;
    public bool AnimateWindows { get; set; } = true;
    /// <summary>Win con la rotellina o con il tasto centrale del mouse cambia workspace.</summary>
    public bool WorkspaceGestures { get; set; } = true;
    public List<AppRule> Rules { get; set; } = new();

    // Pannelli
    public bool HoverTop { get; set; } = true;
    public bool HoverRight { get; set; } = true;
    /// <summary>Barre che seguono la musica, attorno alla copertina nella dashboard.</summary>
    public bool MusicBars { get; set; } = true;
    public bool Notifications { get; set; } = true;
    public bool Banners { get; set; } = true;
    /// <summary>Gli avvisi aspettano la fine del gioco, anche usando un altro schermo.</summary>
    public bool QuietGames { get; set; } = true;
    /// <summary>Il launcher ricorda gli ultimi testi e immagini copiati.</summary>
    public bool ClipboardHistory { get; set; } = true;

    // File
    /// <summary>Il launcher cerca anche tra i file del PC.</summary>
    public bool FindFiles { get; set; } = true;
    /// <summary>Win+E apre l'esplora file di NovaShell invece di quello di Windows.</summary>
    public bool OwnFiles { get; set; } = true;
    /// <summary>Anche gli altri programmi aprono le cartelle con quello di NovaShell, finché è aperta.</summary>
    public bool FilesDefault { get; set; }

    // In gioco
    public GameStatsMode GameStats { get; set; }
    public GameStatsPlace GameStatsPlace { get; set; } = GameStatsPlace.Center;
    public bool GameGpu { get; set; } = true;
    public bool GameCpu { get; set; } = true;
    public bool GameMemory { get; set; } = true;
    public bool GameNetwork { get; set; }
    public bool GameClock { get; set; }

    /// <summary>Azione → combinazione, solo per quelle diverse dal valore iniziale. Vuoto = nessuna.</summary>
    public Dictionary<string, string> Shortcuts { get; set; } = new();

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static DispatcherTimer? _saveTimer;

    private static string FilePath => Path.Combine(App.DataFolder, "impostazioni.json");

    public static Config Current { get; private set; } = Load();

    public static event Action? Changed;

    /// <summary>Modifica le preferenze: si applicano subito e si salvano poco dopo.</summary>
    public static void Set(Action<Config> change)
    {
        change(Current);
        Notify();
    }

    /// <summary>Torna ai valori iniziali, tranne la lingua e i consensi dati al primo avvio.</summary>
    public static void Reset()
    {
        Current = new Config
        {
            Welcomed = Current.Welcomed, Language = Current.Language, SyncWindows = Current.SyncWindows, Notifications = Current.Notifications,
        };
        Notify();
    }

    /// <summary>Per l'esplora file, che le legge soltanto: le ha cambiate NovaShell.</summary>
    public static void Reload()
    {
        Current = Load();
        Changed?.Invoke();
    }

    private static void Notify()
    {
        Changed?.Invoke();
        if (_saveTimer == null)
        {
            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _saveTimer.Tick += (_, _) => Flush();
        }
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    /// <summary>Salva subito, se c'è qualcosa in sospeso.</summary>
    public static void Flush()
    {
        if (_saveTimer is not { IsEnabled: true }) return;
        _saveTimer.Stop();
        try
        {
            // Scrive a parte e poi sostituisce: un'interruzione non lascia un file a metà
            File.WriteAllText(FilePath + ".tmp", JsonSerializer.Serialize(Current, Json));
            File.Move(FilePath + ".tmp", FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Log("Impostazioni non salvate", ex);
        }
    }

    private static Config Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new Config();
            var config = JsonSerializer.Deserialize<Config>(File.ReadAllText(FilePath)) ?? new Config();
            // Il file si può modificare a mano: valori assurdi renderebbero la shell inutilizzabile
            config.Hue = Math.Clamp(config.Hue, 0, 360);
            config.FrameThickness = Math.Clamp(config.FrameThickness, 4, 24);
            config.CornerRadius = Math.Clamp(config.CornerRadius, 8, 32);
            config.AnimationScale = Math.Clamp(config.AnimationScale, 0, 2);
            config.Gap = Math.Clamp(config.Gap, 0, 32);
            config.Shortcuts ??= new();
            config.Rules = (config.Rules ?? new()).Where(r => !string.IsNullOrWhiteSpace(r?.App)).ToList();
            foreach (var rule in config.Rules)
            {
                rule.Workspace = Math.Clamp(rule.Workspace, 0, 9);
                rule.Screen ??= "";
                if (string.IsNullOrWhiteSpace(rule.Name)) rule.Name = rule.App;
            }
            config.WallpaperFolder ??= "";
            return config;
        }
        catch (Exception ex)
        {
            App.Log("Impostazioni illeggibili: uso quelle iniziali e tengo il vecchio file come impostazioni.json.errore", ex);
            try
            {
                File.Copy(FilePath, FilePath + ".errore", overwrite: true);
            }
            catch (IOException)
            {
            }
            return new Config();
        }
    }
}
