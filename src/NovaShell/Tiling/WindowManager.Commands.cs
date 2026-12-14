using NovaShell.Services;
using static NovaShell.Tiling.NativeWindows;

namespace NovaShell.Tiling;

// Le scorciatoie sulla finestra attiva: spostarla, ridimensionarla, chiuderla
public sealed partial class WindowManager
{
    /// <summary>La finestra attiva, se è gestita da qui.</summary>
    private ManagedWindow? Active =>
        _windows.GetValueOrDefault(WindowTools.GetForegroundWindow()) is { } w && w.Workspace == w.Screen.Front ? w : null;

    private static TileNode? ActiveTile(ScreenSpace screen, ManagedWindow? active) =>
        screen.Tree.Find(active ?? screen.LastFocused[screen.Front]);

    public void MoveFocus(Direction direction)
    {
        var screen = ActiveScreen;
        var tile = ActiveTile(screen, Active);
        var target = tile != null ? screen.Tree.Neighbor(tile, direction) : null;
        if (target == null && Beside(screen, direction) is { } other)
        {
            // Oltre il bordo si passa allo schermo accanto
            target = Facing(other, tile?.Bounds ?? screen.Area, direction);
            if (target == null)
            {
                Activate(other);
                Focus(GetShellWindow());
                UpdateBorder();
                return;
            }
        }
        if (tile == null) target ??= screen.Tree.VisibleLeaves.FirstOrDefault();
        if (target != null) Focus(target.Window!.Handle);
    }

    public void MoveWindow(Direction direction)
    {
        var screen = ActiveScreen;
        if (ActiveTile(screen, Active) is not { } tile) return;
        if (screen.Tree.Neighbor(tile, direction) is { } target) (tile.Window, target.Window) = (target.Window, tile.Window);
        else if (Beside(screen, direction) is { } other)
        {
            var window = tile.Window!;
            Transfer(window, other, other.Front, Facing(other, tile.Bounds, direction)?.Window);
            other.LastFocused[other.Front] = window;
            Activate(other);
            UpdateBorder();
            Changed?.Invoke();
            CloseEmptyAside();
        }
        Arrange();
    }

    public void Resize(Direction direction)
    {
        var screen = ActiveScreen;
        if (ActiveTile(screen, Active) is not { } tile) return;
        screen.Tree.Resize(tile, direction, 0.04);
        Arrange();
    }

    public void CloseActive()
    {
        if (Active is { } window) Close(window.Handle);
    }

    public void ToggleMaximize()
    {
        if (Active is { } window) ShowWindowAsync(window.Handle, IsZoomed(window.Handle) ? SW_RESTORE : SW_MAXIMIZE);
    }

    /// <summary>Toglie la finestra dai riquadri e la centra, o ce la rimette.</summary>
    public void ToggleFloating()
    {
        if (Active is not { } window) return;
        var screen = window.Screen;
        var tree = screen.Tree;
        if (tree.Find(window) == null)
        {
            if (!IsResizable(window.Handle)) return;
            screen.LastFocused[screen.Front] = null; // non può dividere sé stessa
            InsertTile(window);
            screen.LastFocused[screen.Front] = window;
        }
        else
        {
            tree.Remove(window);
            Center(window, screen.Area.Width * 6 / 10, screen.Area.Height * 7 / 10);
        }
        Arrange();
    }

    public void ToggleTiling()
    {
        Config.Set(c => c.Tiling = !c.Tiling);
    }

    /// <summary>Passa alla disposizione successiva, solo nel workspace in uso.</summary>
    public void NextLayout()
    {
        var screen = ActiveScreen;
        if (!IsTiling && screen.Front != Aside) return;
        screen.Layouts[screen.Front] = (TileLayout)(((int)screen.Tree.Kind + 1) % Enum.GetValues<TileLayout>().Length);
        Arrange();
    }
}
