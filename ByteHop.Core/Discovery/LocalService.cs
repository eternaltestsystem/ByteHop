using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;

namespace ByteHop.Core.Discovery;

/// <summary>What this device announces in the local network.</summary>
/// <param name="Id">Stable device id; also the mDNS instance name.</param>
/// <param name="Name">Device name shown to others.</param>
/// <param name="MachineName">Name of the computer or phone.</param>
/// <param name="Port">Port of the HTTPS server.</param>
/// <param name="Platform">"Windows", "Linux" or "Android".</param>
public sealed record LocalService(string Id, string Name, string MachineName, int Port, string Platform = "")
{
    public const string ServiceType = "_bytehop._tcp.local";

    /// <summary>Version of the announcement, so later versions can tell older devices apart.</summary>
    public const string ProtocolVersion = "1";

    public string InstanceName => $"{Id}.{ServiceType}";

    public string HostName => $"bytehop-{Id}.local";

    /// <summary>
    /// The records that answer a query for <see cref="ServiceType"/>: PTR, SRV, TXT and an A record per
    /// address. A TTL of zero says goodbye.
    /// </summary>
    internal IReadOnlyList<DnsRecord> ToRecords(IEnumerable<IPAddress> addresses, uint ttl)
    {
        var records = new List<DnsRecord>
        {
            new PtrRecord(ServiceType, ttl, InstanceName),
            new SrvRecord(InstanceName, ttl, (ushort)Port, HostName),
            new TxtRecord(InstanceName, ttl, new Dictionary<string, string>
            {
                ["v"] = ProtocolVersion,
                ["id"] = Id,
                ["name"] = Truncate(Name),
                ["machine"] = Truncate(MachineName),
                ["os"] = Truncate(Platform),
            }),
        };
        records.AddRange(addresses.Select(address => new ARecord(HostName, ttl, address)));
        return records;
    }

    // A TXT entry holds at most 255 bytes including the key.
    private static string Truncate(string value) => value.Length > 100 ? value[..100] : value;

    internal static bool IsServiceType(string name) =>
        string.Equals(name.TrimEnd('.'), ServiceType, StringComparison.OrdinalIgnoreCase);
}
