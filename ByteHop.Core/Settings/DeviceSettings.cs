using System;
using System.Collections.Generic;
using ByteHop.Core.Connection;
using ByteHop.Core.Naming;

namespace ByteHop.Core.Settings;

/// <summary>
/// What other devices may do on this device, and how it presents itself. Every device decides only
/// for itself; what it allows here does not change what it may do elsewhere.
/// </summary>
public sealed class DeviceSettings
{
    public const int MinDeleteModeMinutes = 1;
    public const int MaxDeleteModeMinutes = 60;

    /// <summary>Stable id, also used as the mDNS instance name. Created once.</summary>
    public string DeviceId { get; set; } = string.Empty;

    /// <summary>Private device key (PKCS#8) from <c>DeviceKey</c>, proving this device while pairing. Created once.</summary>
    public byte[]? DeviceKey { get; set; }

    /// <summary>The random name from <c>DeviceNameGenerator</c>. Created once and kept on every start.</summary>
    public string GeneratedName { get; set; } = string.Empty;

    /// <summary>The user's own name for this device, replacing <see cref="GeneratedName"/>.</summary>
    public string? CustomName { get; set; }

    /// <summary>Other devices may put files on this device.</summary>
    public bool AllowPush { get; set; }

    /// <summary>Other devices may delete files on this device, only while delete mode is on.</summary>
    public bool AllowDelete { get; set; }

    /// <summary>
    /// Every pull, push and delete must be confirmed on this device. The settings show the opposite as
    /// „Automatischer Modus“, off by default; switching on delete mode needs a confirmation either way.
    /// </summary>
    public bool ConfirmEach { get; set; } = true;

    /// <summary>How long delete mode lasts, 1 to 60 minutes.</summary>
    public int DeleteModeMinutes { get; set; } = 5;

    /// <summary>The choices for <see cref="MaxListedDevices"/>: a home needs a handful, a company maybe hundreds.</summary>
    public static readonly int[] ListedDeviceChoices = [20, 50, 100, 250, 500, 1000];

    /// <summary>
    /// Most devices the list of nearby devices holds. Anyone in the network can announce devices; the limit keeps
    /// a flood of made-up ones from filling memory and the screen.
    /// </summary>
    public int MaxListedDevices { get; set; } = 250;

    /// <summary><see cref="MaxListedDevices"/>, kept within the choices even if the file was edited by hand.</summary>
    public int ListedDeviceLimit => Math.Clamp(MaxListedDevices, ListedDeviceChoices[0], ListedDeviceChoices[^1]);

    /// <summary>"de" or "en"; <c>null</c> until the first start has picked one.</summary>
    public string? Language { get; set; }

    /// <summary>The shared folders. None by default.</summary>
    public List<string> SharedFolders { get; set; } = new();

    /// <summary>Computers only: small previews of images in the file lists.</summary>
    public bool ShowThumbnails { get; set; } = true;

    /// <summary>Computers only: look for a new version at every start and install it right away. Off by default.</summary>
    public bool AutoUpdate { get; set; }

    /// <summary>The first device seen with each display name; see <see cref="NameWatch"/>.</summary>
    public List<NameEntry> NameOwners { get; set; } = new();

    /// <summary>Devices the user no longer wants a warning about for their name.</summary>
    public List<NameEntry> AcceptedNames { get; set; } = new();

    /// <summary>The device key each device id proved at its first connection; see <c>DeviceKeyPins</c>.</summary>
    public List<PinnedKey> PinnedKeys { get; set; } = new();

    /// <summary>The custom or random name, at most <see cref="DeviceName.MaxLength"/> characters.</summary>
    public string DisplayName =>
        DeviceName.Limit(string.IsNullOrWhiteSpace(CustomName) ? GeneratedName : CustomName);

    public TimeSpan DeleteModeDuration =>
        TimeSpan.FromMinutes(Math.Clamp(DeleteModeMinutes, MinDeleteModeMinutes, MaxDeleteModeMinutes));
}
