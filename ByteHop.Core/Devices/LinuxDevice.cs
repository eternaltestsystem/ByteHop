using System;
using System.IO;
using ByteHop.Core.Files;
using ByteHop.Core.Settings;

namespace ByteHop.Core.Devices;

/// <summary>A Linux computer, independent of the distribution.</summary>
public sealed class LinuxDevice : DesktopDevice
{
    private const char Separator = '/';

    /// <summary>System folders; only fetching from them is allowed.</summary>
    public static readonly ProtectedPathList ProtectedFolders = new(
    [
        "/bin", "/boot", "/dev", "/etc", "/lib", "/lib32", "/lib64", "/libx32", "/proc", "/root", "/run",
        "/sbin", "/sys", "/usr", "/var",
    ], StringComparison.Ordinal, Separator);

    private static readonly Lazy<ProtectedPathList> HomeBin = new(() => new ProtectedPathList(
        [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "bin")],
        StringComparison.Ordinal, Separator));

    public LinuxDevice(DeviceSettings settings, IFolderPicker? folderPicker = null, TimeProvider? time = null,
        string? dataDirectory = null)
        : base(settings, folderPicker, time, dataDirectory)
    {
    }

    public override FileRef NormalizePath(FileRef file)
    {
        var full = LocalFileSystem.ResolveLinks(Path.GetFullPath(file.Path));
        return new FileRef(PathText.TrimEndSeparator(full, Separator));
    }

    public override bool IsSameOrUnder(FileRef path, FileRef root) =>
        PathText.IsSameOrUnder(path.Path, root.Path, StringComparison.Ordinal, Separator);

    /// <summary>
    /// The system folders, and <c>~/bin</c>, which many distributions put in front of the search path for
    /// programs. Hidden folders such as <c>~/.local/bin</c> another device does not reach anyway.
    /// </summary>
    public override bool IsProtectedPath(FileRef file) =>
        ProtectedFolders.Contains(file.Path) || HomeBin.Value.Contains(file.Path);

    /// <summary>
    /// Not implemented yet: keeping a Linux desktop awake differs between desktop environments
    /// (for example <c>systemd-inhibit</c>); to be added with stage 2.
    /// </summary>
    public override void KeepAlive(bool active)
    {
    }
}
