using System;
using ByteHop.Core.Devices;
using ByteHop.Core.Files;
using Xunit;

namespace ByteHop.Core.Tests.Files;

public class ProtectedPathListTests
{
    private static readonly ProtectedPathList WindowsStyle = new(
        [@"C:\Windows", @"C:\Program Files", @"C:\Program Files (x86)", @"C:\ProgramData"],
        StringComparison.OrdinalIgnoreCase, '\\');

    [Theory]
    [InlineData(@"C:\Windows")]
    [InlineData(@"C:\Windows\System32\drivers\etc\hosts")]
    [InlineData(@"c:\windows\system32")]
    [InlineData(@"C:\PROGRAM FILES\App\app.exe")]
    [InlineData(@"C:\Program Files (x86)\App")]
    [InlineData(@"C:\ProgramData\")]
    public void Windows_folders_and_everything_below_are_protected(string path)
    {
        Assert.True(WindowsStyle.Contains(path));
    }

    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"C:\WindowsApps")]
    [InlineData(@"C:\Program Files Backup\file.txt")]
    [InlineData(@"C:\Users\user\Documents\Windows\notes.txt")]
    [InlineData(@"D:\Windows")]
    public void Similar_names_and_other_places_are_not_protected(string path)
    {
        Assert.False(WindowsStyle.Contains(path));
    }

    [Theory]
    [InlineData("/etc", true)]
    [InlineData("/etc/passwd", true)]
    [InlineData("/usr/bin/ls", true)]
    [InlineData("/var/log/syslog", true)]
    [InlineData("/lib64/ld-linux-x86-64.so.2", true)]
    [InlineData("/home/user/etc/notes.txt", false)]
    [InlineData("/etcetera", false)]
    [InlineData("/ETC/passwd", false)]
    [InlineData("/", false)]
    [InlineData("/media/usb/file", false)]
    public void Linux_system_folders_are_protected(string path, bool expected)
    {
        Assert.Equal(expected, LinuxDevice.ProtectedFolders.Contains(path));
    }

    [Fact]
    public void Root_slash_protects_everything()
    {
        var list = new ProtectedPathList(["/"], StringComparison.Ordinal, '/');

        Assert.True(list.Contains("/anything/below"));
    }

    [Fact]
    public void Empty_entries_are_ignored()
    {
        var list = new ProtectedPathList(["", "  ", "/etc"], StringComparison.Ordinal, '/');

        Assert.Single(list.Roots);
        Assert.False(list.Contains("/home"));
    }

    [Theory]
    [InlineData("/storage/emulated/0/Download", '/', "/storage/emulated/0")]
    [InlineData("/storage", '/', "/")]
    [InlineData("/", '/', null)]
    [InlineData(@"C:\Windows\System32", '\\', @"C:\Windows")]
    [InlineData(@"C:\Windows", '\\', @"C:\")]
    [InlineData(@"C:\", '\\', null)]
    public void Parent_of_a_path(string path, char separator, string? expected)
    {
        Assert.Equal(expected, PathText.Parent(path, separator));
    }
}
