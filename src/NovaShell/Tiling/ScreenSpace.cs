using NovaShell.Services;

namespace NovaShell.Tiling;

public sealed class ScreenSpace(WindowManager manager, string name)
{
    public readonly string Name = name;
    internal readonly TileTree[] Trees = Enumerable.Range(0, WindowManager.Aside + 1).Select(_ => new TileTree()).ToArray();
    /// <summary>Disposizioni scelte con la scorciatoia; null per quella delle impostazioni.</summary>
    internal readonly TileLayout?[] Layouts = new TileLayout?[WindowManager.Aside + 1];
    internal readonly ManagedWindow?[] LastFocused = new ManagedWindow?[WindowManager.Aside + 1];
    internal IntPtr Monitor;
    internal WindowTools.PixelRect Area, Inner;
    internal double Scale = 1;
    internal int Gap;

    public int Current { get; internal set; }
    /// <summary>Quello a cui si rivolgono le scorciatoie: il workspace in uso o, se è aperto, quello a scomparsa che gli sta sopra.</summary>
    internal int Front => manager.IsAsideOpen(this) ? WindowManager.Aside : Current;
    internal TileTree Tree => TreeOf(Front);

    /// <summary>Il workspace, con la sua disposizione aggiornata.</summary>
    internal TileTree TreeOf(int workspace)
    {
        Trees[workspace].Kind = Layouts[workspace] ?? (workspace == WindowManager.Aside ? TileLayout.Columns : Config.Current.Layout);
        return Trees[workspace];
    }

    internal bool IsReady => Area.Width > 0 && Area.Height > 0;

    public bool IsOccupied(int workspace) => manager.IsOccupied(this, workspace);
    public void SwitchTo(int workspace) => manager.SwitchTo(this, workspace);
}
