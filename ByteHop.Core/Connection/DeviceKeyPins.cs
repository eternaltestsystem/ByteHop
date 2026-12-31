using System.Linq;
using System.Security.Cryptography;
using ByteHop.Core.Settings;

namespace ByteHop.Core.Connection;

/// <summary>The device key a device id proved at its first connection.</summary>
public sealed class PinnedKey
{
    public string DeviceId { get; set; } = string.Empty;

    public byte[] Key { get; set; } = [];
}

public enum DeviceKeyStatus
{
    /// <summary>No key remembered for this device id yet: the first connection.</summary>
    Unknown,

    /// <summary>The same key as at the first connection.</summary>
    Known,

    /// <summary>Another key, or none at all, although this device id proved a key before.</summary>
    Changed,
}

/// <summary>
/// Remembers the device key of every device id at its first connection, like SSH remembers the key of
/// a server. Whoever copies the id and the name of a known device still lacks its private key, so the
/// next connection gives him away.
/// </summary>
public static class DeviceKeyPins
{
    public static DeviceKeyStatus Check(DeviceSettings settings, string deviceId, byte[]? key)
    {
        var pinned = settings.PinnedKeys.FirstOrDefault(pin => pin.DeviceId == deviceId);
        if (pinned is null)
        {
            return DeviceKeyStatus.Unknown;
        }

        return key is not null && CryptographicOperations.FixedTimeEquals(pinned.Key, key)
            ? DeviceKeyStatus.Known
            : DeviceKeyStatus.Changed;
    }

    /// <summary>After a session started: remembers the key of a device id seen for the first time.</summary>
    /// <returns>True if the settings changed and need saving.</returns>
    public static bool PinIfNew(DeviceSettings settings, string deviceId, byte[]? key)
    {
        if (key is null || Check(settings, deviceId, key) != DeviceKeyStatus.Unknown)
        {
            return false;
        }

        settings.PinnedKeys.Add(new PinnedKey { DeviceId = deviceId, Key = key });
        return true;
    }

    /// <summary>"Nicht mehr warnen": the key shown now replaces the remembered one.</summary>
    public static void Accept(DeviceSettings settings, string deviceId, byte[]? key)
    {
        settings.PinnedKeys.RemoveAll(pin => pin.DeviceId == deviceId);
        if (key is not null)
        {
            settings.PinnedKeys.Add(new PinnedKey { DeviceId = deviceId, Key = key });
        }
    }
}
