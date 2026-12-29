using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Condor2Nmea.Core.Network;

namespace Condor2Nmea.Runtime.Network;

/// <summary>The IPv4 addresses of this computer.</summary>
public static class LocalAddresses
{
    /// <summary>Best first: the address a phone in the same network can most likely reach.</summary>
    public static IReadOnlyList<AdapterAddress> Get()
    {
        try
        {
            var found = new List<AdapterAddress>();
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.OperationalStatus != OperationalStatus.Up ||
                    n.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    continue;
                var props = n.GetIPProperties();
                var hasGateway = props.GatewayAddresses.Any(g =>
                    g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
                var kind = OperatingSystem.IsMacOS() ? MacKind(n.Name) : KindOf(n.NetworkInterfaceType);
                foreach (var a in props.UnicastAddresses)
                    found.Add(new AdapterAddress(n.Name, n.Description, kind, hasGateway, a.Address));
            }
            return LocalAddressRanker.Rank(found);
        }
        catch (Exception)
        {
            return Array.Empty<AdapterAddress>();
        }
    }

    private static AdapterKind KindOf(NetworkInterfaceType type) => type switch
    {
        NetworkInterfaceType.Wireless80211 => AdapterKind.Wlan,
        NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT
            or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.Ethernet3Megabit => AdapterKind.Ethernet,
        _ => AdapterKind.Other,
    };

    /// <summary>
    /// macOS reports WLAN and cable alike, only the names tell the adapters apart: en0, en1 … are WLAN or cable,
    /// bridge100 is the shared internet connection, everything else (utun, vmenet, feth …) is a VPN or virtual.
    /// </summary>
    public static AdapterKind MacKind(string name) =>
        name.StartsWith("en", StringComparison.Ordinal) ? AdapterKind.Network
        : name.StartsWith("bridge", StringComparison.Ordinal) ? AdapterKind.Other
        : AdapterKind.Virtual;
}
