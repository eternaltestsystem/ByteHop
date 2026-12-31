using System.Linq;
using ByteHop.Core.Files;

namespace ByteHop.Core.Naming;

/// <summary>Rules for device names, the own one and those other devices send.</summary>
public static class DeviceName
{
    /// <summary>Longer names push the connection bar and the lists out of shape on a phone.</summary>
    public const int MaxLength = 30;

    /// <summary>
    /// The name without invisible or direction-changing characters, trimmed and cut to <see cref="MaxLength"/>
    /// characters, so another device cannot pass itself off under a name that only looks like a known one.
    /// </summary>
    /// <param name="maxLength">Other texts a device sends about itself, such as its machine name, allow more.</param>
    public static string Limit(string name, int maxLength = MaxLength)
    {
        var trimmed = new string(name.Where(c => !FileNames.IsDeceptive(c)).ToArray()).Trim();
        if (trimmed.Length <= maxLength)
        {
            return trimmed;
        }

        // Do not split an emoji or another character made of two UTF-16 units.
        var length = char.IsHighSurrogate(trimmed[maxLength - 1]) ? maxLength - 1 : maxLength;
        return trimmed[..length].TrimEnd();
    }
}
