using NovaShell.Services;

namespace NovaShell.Tiling;

public sealed class ManagedWindow(IntPtr handle)
{
    public readonly IntPtr Handle = handle;
    public required ScreenSpace Screen;
    public int Workspace;
    /// <summary>Il suo programma, come nelle regole; null finché non serve.</summary>
    internal string? App;
    /// <summary>Schermo e workspace da cui viene, se il suo schermo è stato scollegato.</summary>
    public (ScreenSpace screen, int workspace)? Home;
    public bool IsShown = true, IsMinimized, IsMaximized;
    /// <summary>Appena arrivata: entra insieme al bordo della finestra che le fa posto.</summary>
    public bool IsEntering;
    /// <summary>Finestre di dialogo nascoste insieme a questa.</summary>
    public readonly List<IntPtr> HiddenDialogs = new();
    /// <summary>Quando NovaShell l'ha mostrata o nascosta: Windows lo fa con un po' di ritardo.</summary>
    public string? Reappearance; // com'era quando è tornata in vista, per il registro
    public long ChangedAt;
    /// <summary>Bordo invisibile intorno alla finestra: si può misurare solo mentre è in vista.</summary>
    public WindowTools.PixelRect Margins;
    /// <summary>Ultimo posto assegnato. Se non ci è arrivata, di solito è perché ha una dimensione minima.</summary>
    public WindowTools.PixelRect? Target;
    /// <summary>La misura più piccola che accetta, per la parte che si vede: dichiarata da lei o scoperta provando.</summary>
    public int MinWidth, MinHeight;
    /// <summary>È più grande del suo posto e le è stato già chiesto di nuovo di stringersi.</summary>
    internal bool Insisted;
    internal long PlacedAt;
}

/// <param name="App">Processo o identificativo, come nelle regole.</param>
/// <param name="Id">Identificativo per Windows, come nell'elenco delle app; può essere vuoto.</param>
/// <param name="Workspace">Da 1 a 9; 0 per quello a scomparsa.</param>
public sealed record OpenWindow(IntPtr Handle, string App, string Id, string Name, string Title, int Workspace);

/// <summary>Uno schermo: ha i suoi workspace, indipendenti da quelli degli altri.</summary>
