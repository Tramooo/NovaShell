using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace NovaShell.Services;

/// <summary>La rete di casa vista dal PC: il suo indirizzo, e se Windows la considera privata.</summary>
public sealed record HomeNetwork(IPAddress Address, bool Private)
{
    /// <summary>Null senza rete. Può metterci qualche decimo: non va chiamata sul thread dell'interfaccia.</summary>
    public static HomeNetwork? Find()
    {
        try
        {
            string? used = NetworkDetails.Read()?.Id;
            // Con un router, e vera: una VPN o la rete di una macchina virtuale il telefono non le vede
            var adapter = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up
                            && n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.Wireless80211
                            && n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))
                .OrderByDescending(n => n.Id == used).FirstOrDefault();
            var address = adapter?.GetIPProperties().UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)?.Address;
            return address == null ? null : new HomeNetwork(address, IsPrivate(adapter!.GetIPProperties().GetIPv4Properties().Index));
        }
        catch (Exception ex) when (ex is NetworkInformationException or SocketException)
        {
            return null; // la rete sta cambiando proprio ora
        }
    }

    /// <summary>Nel dubbio no: in una rete pubblica non si ascolta.</summary>
    private static bool IsPrivate(int index)
    {
        try
        {
            using var search = new ManagementObjectSearcher(@"root\StandardCimv2", $"SELECT NetworkCategory FROM MSFT_NetConnectionProfile WHERE InterfaceIndex = {index}");
            using var found = search.Get();
            return found.Cast<ManagementObject>().Any(p => Convert.ToInt32(p["NetworkCategory"]) is 1 or 2); // privata o aziendale
        }
        catch (Exception ex) when (ex is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            App.Log("Tipo di rete non leggibile", ex);
            return false;
        }
    }
}
