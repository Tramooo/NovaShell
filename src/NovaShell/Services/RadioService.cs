using Windows.Devices.Radios;
using Windows.Networking.Connectivity;

namespace NovaShell.Services;

/// <summary>Accende e spegne Wi-Fi e Bluetooth.</summary>
public sealed class RadioService
{
    private IReadOnlyList<Radio> _radios = [];

    public async Task RefreshAsync()
    {
        try
        {
            _radios = await Radio.GetRadiosAsync();
        }
        catch (Exception ex)
        {
            _radios = [];
            App.Log("Wi-Fi e Bluetooth non disponibili", ex);
        }
    }

    /// <summary>Null se il PC non ce l'ha.</summary>
    public bool? IsOn(RadioKind kind)
    {
        var radio = _radios.FirstOrDefault(r => r.Kind == kind);
        return radio == null ? null : radio.State == RadioState.On;
    }

    public async Task SetAsync(RadioKind kind, bool on)
    {
        try
        {
            if (await Radio.RequestAccessAsync() != RadioAccessStatus.Allowed) return;
            foreach (var radio in _radios.Where(r => r.Kind == kind))
                await radio.SetStateAsync(on ? RadioState.On : RadioState.Off);
        }
        catch (Exception ex)
        {
            App.Log($"{kind} non modificato", ex);
        }
    }

    /// <summary>Nome della rete a cui si è collegati, via cavo o Wi-Fi.</summary>
    public static string? NetworkName()
    {
        try
        {
            return NetworkInformation.GetInternetConnectionProfile()?.ProfileName;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
