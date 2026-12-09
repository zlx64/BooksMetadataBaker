using System.Net;
using System.Net.Sockets;

namespace BooksMetadataBaker.Services.Settings;

/// <summary>Classifies client addresses for the settings page protection.</summary>
public static class NetworkAccess
{
    /// <summary>
    /// True for loopback and private/link-local ranges: 127/8, 10/8,
    /// 172.16/12, 192.168/16, 169.254/16, 100.64/10 (CGNAT, e.g. Tailscale),
    /// ::1, fc00::/7 and fe80::/10 (IPv4-mapped IPv6 included).
    /// </summary>
    public static bool IsLocalOrPrivate(IPAddress? address)
    {
        if (address is null)
            return false;
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address))
            return true;

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return b[0] == 10
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254)
                || (b[0] == 100 && b[1] >= 64 && b[1] <= 127);
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = address.GetAddressBytes();
            return (b[0] & 0xFE) == 0xFC              // fc00::/7 unique local
                || (b[0] == 0xFE && (b[1] & 0xC0) == 0x80); // fe80::/10 link-local
        }
        return false;
    }
}
