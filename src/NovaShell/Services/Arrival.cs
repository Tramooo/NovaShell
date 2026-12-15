using System.Runtime.InteropServices;

namespace NovaShell.Services;

/// <summary>
/// Le finestre degli altri programmi si vedono un istante dove le mette Windows, prima che il tiling le sposti.
/// Le nostre (l'esplora file è un processo a parte) nascono invisibili, e si scoprono quando hanno il loro posto.
/// </summary>
internal static class Arrival
{
    private const string Mark = "NovaShell.Arriving";
    private const nint Anywhere = int.MinValue;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetPropW(IntPtr window, string name, IntPtr value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetPropW(IntPtr window, string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr RemovePropW(IntPtr window, string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out WindowTools.PixelRect rect);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    /// <summary>È al suo posto, o il tiling non la sposterà: può mostrarsi.</summary>
    public static readonly uint PlacedMessage = RegisterWindowMessageW("NovaShell.Placed");

    /// <summary>Prima di mostrarla.</summary>
    public static void Begin(IntPtr window)
    {
        SetPropW(window, Mark, 1);
        SetFades(window, false); // scoprendola, Windows la farebbe comparire in dissolvenza e si rivedrebbe lo sfondo
        WindowTools.Cloak(window, true);
    }

    public static void End(IntPtr window)
    {
        WindowTools.Cloak(window, false);
        RemovePropW(window, Mark);
        Later.Run(500, () => SetFades(window, true)); // chiudendola e riducendola a icona servono
    }

    private static void SetFades(IntPtr window, bool on)
    {
        const int DWMWA_TRANSITIONS_FORCEDISABLED = 3;
        int disabled = on ? 0 : 1;
        DwmSetWindowAttribute(window, DWMWA_TRANSITIONS_FORCEDISABLED, ref disabled, sizeof(int));
    }

    public static bool Is(IntPtr window) => GetPropW(window, Mark) != IntPtr.Zero;

    /// <param name="place">Dove NovaShell la sta portando; null se può restare dov'è.</param>
    public static void Placed(IntPtr window, WindowTools.PixelRect? place = null)
    {
        if (!Is(window)) return;
        if (place is { } to) PostMessageW(window, PlacedMessage, to.Left, to.Top);
        else PostMessageW(window, PlacedMessage, Anywhere, Anywhere);
    }

    /// <summary>Se è già arrivata nel posto annunciato dal messaggio: lo spostamento può compiersi un attimo dopo.</summary>
    public static bool IsThere(IntPtr window, (nint left, nint top) place)
    {
        if (place.left == Anywhere) return true;
        return GetWindowRect(window, out var now) && now.Left == place.left && now.Top == place.top;
    }
}
