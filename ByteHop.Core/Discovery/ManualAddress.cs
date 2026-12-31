using System.Linq;
using System.Net;
using System.Net.Sockets;

namespace ByteHop.Core.Discovery;

public enum ManualAddressResult
{
    Valid,
    Invalid,
    NotLocal,
}

/// <summary>An address typed in by hand, for when two devices do not find each other, for example in a hotspot.</summary>
public static class ManualAddress
{
    /// <summary>
    /// Reads "192.168.178.23" or "192.168.178.23:47814"; without a port <paramref name="defaultPort"/> is used.
    /// Only private addresses are allowed, as for devices that were found.
    /// </summary>
    public static ManualAddressResult TryParse(string? text, int defaultPort, out IPEndPoint endpoint)
    {
        endpoint = new IPEndPoint(IPAddress.None, defaultPort);
        if (string.IsNullOrWhiteSpace(text) || !IPEndPoint.TryParse(text.Trim(), out var parsed))
        {
            return ManualAddressResult.Invalid;
        }

        // The parser also takes short forms such as "192.168.178" (read as 192.168.0.178): a typo, not an address.
        if (parsed.Address.AddressFamily == AddressFamily.InterNetwork && text.Trim().Split(':')[0].Count(c => c == '.') != 3)
        {
            return ManualAddressResult.Invalid;
        }

        var address = parsed.Address.IsIPv4MappedToIPv6 ? parsed.Address.MapToIPv4() : parsed.Address;
        if (!PrivateNetwork.IsPrivate(address))
        {
            return ManualAddressResult.NotLocal;
        }

        endpoint = new IPEndPoint(address, parsed.Port == 0 ? defaultPort : parsed.Port);
        return ManualAddressResult.Valid;
    }
}
