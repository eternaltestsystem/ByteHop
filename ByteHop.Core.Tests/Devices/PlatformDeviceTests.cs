using System;
using System.IO;
using ByteHop.Core.Devices;
using ByteHop.Core.Files;
using ByteHop.Core.Sessions;
using ByteHop.Core.Settings;
using Xunit;

namespace ByteHop.Core.Tests.Devices;

/// <summary>Rules that need the real file system of their platform; skipped elsewhere.</summary>
public sealed class PlatformDeviceTests : IDisposable
{
    private readonly TestFolder _folder = new();
    private readonly DeviceSettings _settings = new() { DeviceId = "test", GeneratedName = "BlueFoxRiver" };

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void Linux_a_link_into_etc_is_resolved_and_protected()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only.");
        var device = new LinuxDevice(_settings, dataDirectory: _folder.Combine("data"));
        var link = _folder.Combine("innocent");
        Directory.CreateSymbolicLink(link, "/etc");

        var normalized = device.NormalizePath(new FileRef(Path.Combine(link, "passwd")));

        Assert.Equal("/etc/passwd", normalized.Path);
        Assert.True(device.IsProtectedPath(normalized));
    }

    [Fact]
    public void Linux_a_link_inside_a_share_pointing_outside_is_refused()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only.");
        var device = new LinuxDevice(_settings, dataDirectory: _folder.Combine("data"));
        Directory.CreateDirectory(_folder.Combine("share"));
        _folder.CreateFile("private/secret.txt");
        Directory.CreateSymbolicLink(_folder.Combine("share", "shortcut"), _folder.Combine("private"));
        var share = new Share("s1", "share", new FileRef(_folder.Combine("share")));

        Assert.Throws<RequestDeniedException>(() => device.ResolveInShare(share, "shortcut/secret.txt"));
    }

    [Fact]
    public void Linux_a_link_to_something_missing_outside_the_share_is_refused_so_nothing_is_created_through_it()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only.");
        var device = new LinuxDevice(_settings, dataDirectory: _folder.Combine("data"));
        Directory.CreateDirectory(_folder.Combine("share"));
        var outside = _folder.Combine("outside", "autostart.desktop");
        File.CreateSymbolicLink(_folder.Combine("share", "notes.txt"), outside);
        var share = new Share("s1", "share", new FileRef(_folder.Combine("share")));

        Assert.Equal(outside, device.NormalizePath(new FileRef(_folder.Combine("share", "notes.txt"))).Path);
        Assert.Throws<RequestDeniedException>(() => device.ResolveInShare(share, "notes.txt"));
    }

    [Fact]
    public void Linux_home_folders_are_not_protected()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only.");
        var device = new LinuxDevice(_settings, dataDirectory: _folder.Combine("data"));

        Assert.False(device.IsProtectedPath(device.NormalizePath(new FileRef(_folder.Combine("file.txt")))));
    }

    [Fact]
    public void Windows_system_folders_are_protected_in_any_spelling()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        var device = new WindowsDevice(_settings, dataDirectory: _folder.Combine("data"));
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        Assert.True(device.IsProtectedPath(device.NormalizePath(new FileRef(Path.Combine(windows, "System32")))));
        Assert.True(device.IsProtectedPath(device.NormalizePath(
            new FileRef(Path.Combine(windows.ToUpperInvariant(), "new.txt")))));
        Assert.True(device.IsProtectedPath(device.NormalizePath(
            new FileRef(Path.Combine(windows, "..", Path.GetFileName(windows), "x.txt")))));
    }

    [Fact]
    public void Windows_short_name_of_program_files_is_protected()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        var device = new WindowsDevice(_settings, dataDirectory: _folder.Combine("data"));
        var root = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles))!;
        var shortName = Path.Combine(root, "PROGRA~1");
        Assert.SkipUnless(Directory.Exists(shortName), "8.3 names are switched off on this drive.");

        Assert.True(device.IsProtectedPath(device.NormalizePath(new FileRef(Path.Combine(shortName, "app.exe")))));
    }

    [Fact]
    public void Windows_recycle_bin_and_volume_information_are_protected()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        var device = new WindowsDevice(_settings, dataDirectory: _folder.Combine("data"));

        Assert.True(device.IsProtectedPath(new FileRef(@"D:\$Recycle.Bin\S-1-5-21\file")));
        Assert.True(device.IsProtectedPath(new FileRef(@"C:\System Volume Information\x")));
    }

    [Fact]
    public void Windows_user_folders_are_not_protected()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        var device = new WindowsDevice(_settings, dataDirectory: _folder.Combine("data"));

        Assert.False(device.IsProtectedPath(device.NormalizePath(new FileRef(_folder.Combine("file.txt")))));
    }

    [Fact]
    public void Windows_comparison_ignores_case()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        var device = new WindowsDevice(_settings, dataDirectory: _folder.Combine("data"));

        Assert.True(device.IsSameOrUnder(new FileRef(@"c:\users\user\a.txt"), new FileRef(@"C:\Users\User")));
    }
}
