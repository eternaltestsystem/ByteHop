using System.Net;
using ByteHop.Core.Naming;

namespace ByteHop.Core.Sessions;

/// <summary>Another device found in the local network.</summary>
/// <param name="Id">Its stable device id.</param>
/// <param name="Name">Its device name, random or chosen by its user.</param>
/// <param name="MachineName">Name of the computer or phone, appended when two names clash.</param>
/// <param name="Address">Private address it can be reached at.</param>
/// <param name="Port">Port of its HTTPS server.</param>
/// <param name="Platform">"Windows", "Linux" or "Android"; empty if the device did not say.</param>
public sealed record Peer(string Id, string Name, string MachineName, IPAddress Address, int Port, string Platform = "")
{
    /// <summary>Cut to <see cref="DeviceName.MaxLength"/>, also when an older version sends a longer name.</summary>
    public string Name { get; init; } = DeviceName.Limit(Name);

    // Like the name, these come from the other device and are shown: no hidden characters, no endless text.
    public string Id { get; init; } = DeviceName.Limit(Id, 64);

    public string MachineName { get; init; } = DeviceName.Limit(MachineName, 64);

    public string Platform { get; init; } = DeviceName.Limit(Platform, 16);

    public bool IsAddressOnly => Id.Length == 0;

    /// <summary>
    /// A device known only by the address typed in by hand: id and name are still unknown and come from
    /// its answer to the connection request.
    /// </summary>
    public static Peer ForAddress(IPAddress address, int port) => new(string.Empty, address.ToString(), string.Empty, address, port);
}
