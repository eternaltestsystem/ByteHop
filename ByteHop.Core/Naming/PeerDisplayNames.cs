using System;
using System.Collections.Generic;
using System.Linq;

namespace ByteHop.Core.Naming;

/// <summary>A device as it appears in the device list.</summary>
public sealed record NamedDevice(string Id, string Name, string MachineName);

/// <summary>
/// Builds the names shown in the device list. If two devices have the same name, the name of the
/// computer or phone is appended to each of them, for example <c>BlueFoxRiver (DESKTOP-4F2)</c>.
/// </summary>
public static class PeerDisplayNames
{
    /// <param name="devices">All visible devices, including this one.</param>
    /// <returns>Display name per device id.</returns>
    public static IReadOnlyDictionary<string, string> Build(IEnumerable<NamedDevice> devices)
    {
        var list = devices.ToList();
        var clashing = list
            .GroupBy(device => device.Name, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return list.ToDictionary(
            device => device.Id,
            device => clashing.Contains(device.Name) && !string.IsNullOrWhiteSpace(device.MachineName)
                ? $"{device.Name} ({device.MachineName})"
                : device.Name);
    }
}
