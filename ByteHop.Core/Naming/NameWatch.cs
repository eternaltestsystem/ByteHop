using System;
using System.Collections.Generic;
using System.Linq;
using ByteHop.Core.Settings;

namespace ByteHop.Core.Naming;

/// <summary>A display name together with the id of a device that uses it.</summary>
public sealed class NameEntry
{
    public string Name { get; set; } = string.Empty;

    public string DeviceId { get; set; } = string.Empty;
}

/// <summary>
/// Notices a device that shows up with the display name of another device. The first device seen
/// with a name owns it; another device with the same name is flagged until the user accepts it.
/// The device id, not the network card's address, tells devices apart: Android does not hand out
/// its own address to apps and changes it per network.
/// </summary>
public static class NameWatch
{
    /// <summary>Most name owners remembered.</summary>
    internal const int MaxRemembered = 2000;

    /// <summary>
    /// Returns the ids of the devices to warn about and remembers the owner of every name seen for
    /// the first time.
    /// </summary>
    /// <param name="settings">Holds the owners and the accepted devices; changed in place.</param>
    /// <param name="ownName">This device's display name: another device using it is flagged too.</param>
    /// <param name="peers">The visible devices, in the order they appeared.</param>
    /// <param name="changed">True if a new owner was remembered and the settings need saving.</param>
    public static IReadOnlySet<string> Check(DeviceSettings settings, string ownName,
        IEnumerable<(string Id, string Name)> peers, out bool changed)
    {
        changed = false;
        var flagged = new HashSet<string>(StringComparer.Ordinal);
        // Looked up by look-alike form once per call instead of comparing every owner with every device.
        var owners = new Dictionary<string, NameEntry>(StringComparer.Ordinal);
        foreach (var entry in settings.NameOwners)
        {
            owners.TryAdd(NameSkeleton.Of(entry.Name), entry);
        }

        foreach (var (id, name) in peers)
        {
            var key = name.Trim();
            if (key.Length == 0 || IsAccepted(settings, key, id))
            {
                continue;
            }

            if (Same(key, ownName))
            {
                flagged.Add(id);
                continue;
            }

            var skeleton = NameSkeleton.Of(key);
            if (!owners.TryGetValue(skeleton, out var owner))
            {
                if (MakeRoom(settings))
                {
                    var entry = new NameEntry { Name = key, DeviceId = id };
                    settings.NameOwners.Add(entry);
                    owners[skeleton] = entry;
                    changed = true;
                }
            }
            else if (owner.DeviceId != id)
            {
                flagged.Add(id);
            }
        }

        return flagged;
    }

    /// <summary>"Nicht mehr warnen": this device may use this name from now on.</summary>
    public static void Accept(DeviceSettings settings, string name, string deviceId)
    {
        var key = name.Trim();
        if (!IsAccepted(settings, key, deviceId))
        {
            settings.AcceptedNames.Add(new NameEntry { Name = key, DeviceId = deviceId });
        }
    }

    /// <summary>
    /// Anyone in the network can announce names, so the list must not grow without end. When it is full, the
    /// oldest owner never connected to (no remembered device key) goes; the owners of devices one has really
    /// met always stay, or a flood of names could push them out and let another device take over their name.
    /// </summary>
    /// <returns>False if there is no room: the name is then not remembered.</returns>
    private static bool MakeRoom(DeviceSettings settings)
    {
        if (settings.NameOwners.Count < MaxRemembered)
        {
            return true;
        }

        var stranger = settings.NameOwners.FindIndex(entry => settings.PinnedKeys.All(pin => pin.DeviceId != entry.DeviceId));
        if (stranger < 0)
        {
            return false;
        }

        settings.NameOwners.RemoveAt(stranger);
        return true;
    }

    private static bool IsAccepted(DeviceSettings settings, string name, string deviceId) =>
        settings.AcceptedNames.Any(entry => entry.DeviceId == deviceId && Same(entry.Name, name));

    /// <summary>Names that look the same count as the same, also with look-alike letters (<see cref="NameSkeleton"/>).</summary>
    private static bool Same(string a, string b) => NameSkeleton.Of(a) == NameSkeleton.Of(b);
}
