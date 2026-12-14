using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace MTDesk;

public enum NetworkMode { Radmin, Tailscale, Custom }

public static class Network
{
    public static string Name(NetworkMode mode) => mode switch
    {
        NetworkMode.Radmin => "Radmin VPN",
        NetworkMode.Tailscale => "Tailscale",
        _ => "IP próprio",
    };

    public static IPAddress? FindVpnAddress(NetworkMode mode) =>
        Adapters()
            .Where(a => a.Adapter.Name.Contains(mode.ToString(), StringComparison.OrdinalIgnoreCase)
                     || a.Adapter.Description.Contains(mode.ToString(), StringComparison.OrdinalIgnoreCase))
            .Select(a => a.Info.Address)
            .FirstOrDefault(address => InVpnRange(mode, address));

    public static List<IPAddress> LocalAddresses() =>
        Adapters().Select(a => a.Info.Address).Where(a => !IPAddress.IsLoopback(a)).ToList();

    public static bool IsAllowed(NetworkMode mode, IPAddress? custom, IPAddress local, IPAddress remote)
    {
        if (local.IsIPv4MappedToIPv6) local = local.MapToIPv4();
        if (remote.IsIPv4MappedToIPv6) remote = remote.MapToIPv4();
        if (IPAddress.IsLoopback(remote)) return true;
        if (remote.AddressFamily != AddressFamily.InterNetwork) return false;

        if (mode != NetworkMode.Custom)
            return InVpnRange(mode, local) && InVpnRange(mode, remote);

        if (custom is null || !local.Equals(custom)) return false;
        var mask = Adapters().FirstOrDefault(a => a.Info.Address.Equals(custom)).Info?.IPv4Mask;
        return mask is not null && SameSubnet(local, remote, mask);
    }

    public static bool InVpnRange(NetworkMode mode, IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = address.GetAddressBytes();
        return mode switch
        {
            NetworkMode.Radmin => b[0] == 26,
            NetworkMode.Tailscale => b[0] == 100 && (b[1] & 0xC0) == 64,
            _ => false,
        };
    }

    public static bool SameSubnet(IPAddress first, IPAddress second, IPAddress mask)
    {
        var a = first.GetAddressBytes();
        var b = second.GetAddressBytes();
        var m = mask.GetAddressBytes();
        // Máscara menor que /8 liberaria praticamente a internet inteira.
        if (a.Length != 4 || b.Length != 4 || m.Length != 4 || m[0] != 255) return false;
        for (int i = 0; i < 4; i++)
            if ((a[i] & m[i]) != (b[i] & m[i])) return false;
        return true;
    }

    private static IEnumerable<(NetworkInterface Adapter, UnicastIPAddressInformation Info)> Adapters() =>
        from adapter in NetworkInterface.GetAllNetworkInterfaces()
        where adapter.OperationalStatus == OperationalStatus.Up
        from info in adapter.GetIPProperties().UnicastAddresses
        where info.Address.AddressFamily == AddressFamily.InterNetwork
        select (adapter, info);
}
