using System.Net.NetworkInformation;
using System.Net.Sockets;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Networking.Connectivity;

namespace NovaShell.Services;

/// <summary>La scheda di rete in uso: indirizzo, velocità e quanti dati sono passati.</summary>
public sealed record NetworkDetails(string Id, string? Address, long LinkSpeed, long Received, long Sent, DateTime Time)
{
    /// <summary>Null se non c'è una connessione.</summary>
    public static NetworkDetails? Read()
    {
        try
        {
            if (NetworkInformation.GetInternetConnectionProfile()?.NetworkAdapter?.NetworkAdapterId is not { } id) return null;
            var adapter = NetworkInterface.GetAllNetworkInterfaces()
                .FirstOrDefault(n => Guid.TryParse(n.Id, out var guid) && guid == id);
            if (adapter == null) return null;
            string? address = adapter.GetIPProperties().UnicastAddresses
                .FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString();
            var traffic = adapter.GetIPStatistics();
            return new NetworkDetails(adapter.Id, address, adapter.Speed, traffic.BytesReceived, traffic.BytesSent, DateTime.UtcNow);
        }
        catch (Exception)
        {
            return null; // la rete sta cambiando proprio ora
        }
    }
}

/// <summary>Un dispositivo Bluetooth già associato al PC.</summary>
public sealed record BluetoothDeviceInfo(string Name, bool Connected)
{
    private const string IsConnected = "System.Devices.Aep.IsConnected";

    public static async Task<List<BluetoothDeviceInfo>> PairedAsync()
    {
        var found = new List<BluetoothDeviceInfo>();
        foreach (string selector in new[]
                 { BluetoothDevice.GetDeviceSelectorFromPairingState(true), BluetoothLEDevice.GetDeviceSelectorFromPairingState(true) })
        {
            try
            {
                foreach (var device in await DeviceInformation.FindAllAsync(selector, [IsConnected]))
                {
                    if (device.Name.Length == 0) continue;
                    found.Add(new BluetoothDeviceInfo(device.Name, device.Properties.TryGetValue(IsConnected, out var on) && on is true));
                }
            }
            catch (Exception ex)
            {
                App.Log("Dispositivi Bluetooth non disponibili", ex);
            }
        }
        // Molti compaiono due volte, come Bluetooth classico e a basso consumo
        return found.GroupBy(d => d.Name).Select(g => new BluetoothDeviceInfo(g.Key, g.Any(d => d.Connected)))
            .OrderByDescending(d => d.Connected).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}
