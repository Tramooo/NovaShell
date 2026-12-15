using NovaShell.Services;

namespace NovaShell.Tiling;

// Come si scrive su file dove stanno le finestre. Dei programmi c'è solo il nome del processo: mai i titoli, che possono dire cosa si sta facendo

/// <param name="Process">Con il nome evita di scambiarla per una finestra nuova che ha riusato lo stesso numero.</param>
internal sealed record SavedWindow(long Handle, uint Process, string App, bool Minimized, int[] Margins, int MinWidth, int MinHeight);

/// <summary>Un riquadro o una divisione, come <see cref="TileNode"/>.</summary>
internal sealed record SavedTile(SavedWindow? Window, SavedTile? First, SavedTile? Second, bool SideBySide, double Ratio, bool Even);

internal sealed record SavedTree(TileLayout Kind, bool Wide, int Main, SavedTile? Root);

/// <param name="Layout">Quella scelta con la scorciatoia; null per quella delle impostazioni.</param>
/// <param name="Free">Le finestre fuori dai riquadri.</param>
/// <param name="Focused">L'ultima usata; 0 se non c'è.</param>
internal sealed record SavedWorkspace(TileLayout? Layout, SavedTree Tree, List<SavedWindow> Free, long Focused);

/// <param name="Workspaces">L'ultimo è quello a scomparsa.</param>
internal sealed record SavedScreen(string Name, int Current, List<SavedWorkspace> Workspaces);

internal sealed record SavedPlaces(string Active, List<SavedScreen> Screens);
