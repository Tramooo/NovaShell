using System.Windows.Input;

namespace NovaShell.Services;

/// <summary>Combinazione con il tasto Win, che è sempre sottinteso.</summary>
public readonly record struct Shortcut(ModifierKeys Modifiers, Key Key)
{
    /// <summary>Testo per il file delle impostazioni, per esempio "Shift+T".</summary>
    public override string ToString() => string.Join("+", Parts().Append(Key.ToString()));

    /// <summary>Testo da mostrare, per esempio "Win + Shift + T".</summary>
    public string Label => string.Join(" + ", Parts().Prepend("Win").Append(Key switch
    {
        >= Key.D0 and <= Key.D9 => ((int)(Key - Key.D0)).ToString(),
        Key.Return => Lang.T("Invio", "Enter"),
        Key.Space => Lang.T("Spazio", "Space"),
        Key.Back => "Backspace",
        Key.OemComma => ",",
        Key.OemPeriod => ".",
        Key.OemMinus => "-",
        Key.OemPlus => "+",
        _ => Key.ToString(),
    }));

    private IEnumerable<string> Parts()
    {
        if (Modifiers.HasFlag(ModifierKeys.Control)) yield return "Ctrl";
        if (Modifiers.HasFlag(ModifierKeys.Alt)) yield return "Alt";
        if (Modifiers.HasFlag(ModifierKeys.Shift)) yield return "Shift";
    }

    public static Shortcut? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var modifiers = ModifierKeys.None;
        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        foreach (string part in parts[..^1])
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl": modifiers |= ModifierKeys.Control; break;
                case "alt": modifiers |= ModifierKeys.Alt; break;
                case "shift": modifiers |= ModifierKeys.Shift; break;
                default: return null;
            }
        }
        return Enum.TryParse(parts[^1], ignoreCase: true, out Key key) && key != Key.None ? new Shortcut(modifiers, key) : null;
    }
}

/// <summary>Un'azione a cui si può assegnare una scorciatoia.</summary>
public sealed record ShellAction(string Id, string Italian, string English, string DefaultShortcut)
{
    public string Title => Lang.T(Italian, English);

    // Evitano le combinazioni di Windows, tranne quelle di funzioni che NovaShell sostituisce (A, T e B, che si muovono nella taskbar, E, che apre Esplora file, Z, che affianca le finestre, Tab, che mostra i desktop, Shift+S, che cattura lo schermo, e V, che mostra gli appunti)
    // e Q, che apre la ricerca: resta su Win+S
    public static readonly ShellAction[] All =
    [
        new("dashboard", "Apri la dashboard", "Open the dashboard", "Alt+C"),
        new("quick", "Apri notifiche e controlli rapidi", "Open notifications and quick controls", "A"),
        new("session", "Apri il pannello di sessione", "Open the session panel", ""),
        new("settings", "Apri le impostazioni di NovaShell", "Open NovaShell settings", "Alt+OemComma"),
        new("terminal", "Apri il terminale", "Open the terminal", "T"),
        new("browser", "Apri il browser", "Open the browser", "B"),
        new("files", "Apri i file", "Open files", "E"),
        new("close", "Chiudi la finestra", "Close the window", "Q"),
        new("maximize", "Ingrandisci o ripristina", "Maximize or restore", "Alt+Return"),
        new("float", "Finestra libera o a riquadro", "Float or tile the window", "Alt+V"),
        new("clipboard", "Incolla qualcosa copiato prima", "Paste something copied earlier", "V"),
        new("capture", "Cattura lo schermo", "Capture the screen", "Shift+S"),
        new("gamestats", "In gioco: metriche complete, solo FPS o nascoste", "In game: all metrics, FPS only or hidden", "Shift+F"),
        new("overview", "Mostra tutti i workspace", "Show all workspaces", "Tab"),
        new("aside", "Mostra o nascondi il workspace a scomparsa", "Show or hide the scratchpad", "Z"),
        new("setaside", "Metti da parte la finestra, o riportala", "Set the window aside, or bring it back", "Shift+Z"),
        new("tiling", "Sospendi o riattiva il tiling", "Pause or resume tiling", "Alt+P"),
        new("layout", "Cambia disposizione nel workspace", "Change the layout of the workspace", "Alt+O"),
    ];

    public Shortcut? Shortcut => Services.Shortcut.Parse(
        Config.Current.Shortcuts.TryGetValue(Id, out string? custom) ? custom : DefaultShortcut);

    /// <summary>Le combinazioni usate da frecce e workspace, che non si cambiano.</summary>
    public static bool IsReserved(Shortcut s) =>
        (s.Key is Key.Left or Key.Up or Key.Right or Key.Down && s.Modifiers is ModifierKeys.None or ModifierKeys.Shift or (ModifierKeys.Control | ModifierKeys.Shift))
        || (s.Key is >= Key.D1 and <= Key.D9 && s.Modifiers is ModifierKeys.None or ModifierKeys.Shift)
        || s is { Modifiers: ModifierKeys.None, Key: Key.L or Key.G }; // blocco e Game Bar: Windows le vede comunque

    /// <summary>Assegna la combinazione, togliendola all'azione che la usava.</summary>
    public void Assign(Shortcut? shortcut) => Config.Set(config =>
    {
        if (shortcut != null)
            foreach (var other in All)
                if (other != this && other.Shortcut == shortcut) config.Shortcuts[other.Id] = "";

        string text = shortcut?.ToString() ?? "";
        if (Services.Shortcut.Parse(DefaultShortcut) == shortcut) config.Shortcuts.Remove(Id);
        else config.Shortcuts[Id] = text;
    });
}
