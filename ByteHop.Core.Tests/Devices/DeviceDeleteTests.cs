using System;
using System.IO;
using System.Threading.Tasks;
using ByteHop.Core.Files;
using ByteHop.Core.Sessions;
using ByteHop.Core.Settings;
using Xunit;

namespace ByteHop.Core.Tests.Devices;

/// <summary>Deletes requested by another device, checked on the device that owns the files.</summary>
public sealed class DeviceDeleteTests : IDisposable
{
    private readonly TestFolder _folder = new();
    private readonly ManualTime _time = new();
    private readonly DeviceSettings _settings = new()
        { DeviceId = "test", GeneratedName = "BlueFoxRiver", AllowDelete = true, DeleteModeMinutes = 5 };

    public void Dispose() => _folder.Dispose();

    private (Core.Devices.DesktopDevice Device, Share Share, FileRef File) Arrange()
    {
        var device = TestDevices.CreateDesktop(_folder.Combine("data"), _time, _settings);
        var share = new Share("s1", "share", new FileRef(_folder.Combine("share")));
        var file = new FileRef(_folder.CreateFile("share/photo.jpg"));
        return (device, share, file);
    }

    [Fact]
    public async Task Delete_in_active_delete_mode_moves_the_file_to_the_trash()
    {
        var (device, share, file) = Arrange();
        device.DeleteMode.Activate(_settings.DeleteModeDuration);

        await device.DeleteAsync(share, file);

        Assert.False(File.Exists(file.Path));
        Assert.Single(device.Trash.List());
    }

    [Fact]
    public async Task Delete_is_refused_when_not_allowed_in_the_settings()
    {
        _settings.AllowDelete = false;
        var (device, share, file) = Arrange();
        device.DeleteMode.Activate(_settings.DeleteModeDuration);

        var denied = await Assert.ThrowsAsync<RequestDeniedException>(() => device.DeleteAsync(share, file));

        Assert.Equal(DenialReason.DeleteNotAllowed, denied.Reason);
        Assert.True(File.Exists(file.Path));
    }

    [Fact]
    public async Task Delete_is_refused_without_delete_mode()
    {
        var (device, share, file) = Arrange();

        var denied = await Assert.ThrowsAsync<RequestDeniedException>(() => device.DeleteAsync(share, file));

        Assert.Equal(DenialReason.DeleteModeInactive, denied.Reason);
    }

    [Fact]
    public async Task Delete_is_refused_once_delete_mode_has_run_out()
    {
        var (device, share, file) = Arrange();
        device.DeleteMode.Activate(_settings.DeleteModeDuration);
        _time.Advance(TimeSpan.FromMinutes(5));

        var denied = await Assert.ThrowsAsync<RequestDeniedException>(() => device.DeleteAsync(share, file));

        Assert.Equal(DenialReason.DeleteModeInactive, denied.Reason);
        Assert.True(File.Exists(file.Path));
    }

    [Fact]
    public async Task Delete_outside_the_share_is_refused()
    {
        var (device, share, _) = Arrange();
        var outside = new FileRef(_folder.CreateFile("private/secret.txt"));
        device.DeleteMode.Activate(_settings.DeleteModeDuration);

        var denied = await Assert.ThrowsAsync<RequestDeniedException>(() => device.DeleteAsync(share, outside));

        Assert.Equal(DenialReason.OutsideShare, denied.Reason);
        Assert.True(File.Exists(outside.Path));
    }

    [Fact]
    public async Task Delete_with_dot_dot_escaping_the_share_is_refused()
    {
        var (device, share, _) = Arrange();
        var secret = _folder.CreateFile("private/secret.txt");
        var sneaky = new FileRef(Path.Combine(share.Root.Path, "..", "private", "secret.txt"));
        device.DeleteMode.Activate(_settings.DeleteModeDuration);

        var denied = await Assert.ThrowsAsync<RequestDeniedException>(() => device.DeleteAsync(share, sneaky));

        Assert.Equal(DenialReason.OutsideShare, denied.Reason);
        Assert.True(File.Exists(secret));
    }

    [Fact]
    public async Task The_shared_folder_itself_cannot_be_deleted()
    {
        var (device, share, _) = Arrange();
        device.DeleteMode.Activate(_settings.DeleteModeDuration);

        var denied = await Assert.ThrowsAsync<RequestDeniedException>(() => device.DeleteAsync(share, share.Root));

        Assert.Equal(DenialReason.ShareRoot, denied.Reason);
    }

    [Theory]
    [InlineData("photo.jpg")]
    [InlineData("sub/photo.jpg")]
    public void Paths_inside_the_share_resolve(string relative)
    {
        var (device, share, _) = Arrange();

        var resolved = device.ResolveInShare(share, relative);

        Assert.True(device.IsSameOrUnder(resolved, device.NormalizePath(share.Root)));
    }

    [Theory]
    [InlineData("../private/secret.txt")]
    [InlineData("sub/../../private/secret.txt")]
    public void Paths_leaving_the_share_are_refused(string relative)
    {
        var (device, share, _) = Arrange();

        var denied = Assert.Throws<RequestDeniedException>(() => device.ResolveInShare(share, relative));

        Assert.Equal(DenialReason.OutsideShare, denied.Reason);
    }

    [Fact]
    public void An_absolute_path_from_the_other_device_cannot_leave_the_share()
    {
        var (device, share, _) = Arrange();
        var outside = _folder.Combine("private", "secret.txt");

        if (OperatingSystem.IsWindows())
        {
            // A path with a drive letter is refused.
            var denied = Assert.Throws<RequestDeniedException>(() => device.ResolveInShare(share, outside));
            Assert.Equal(DenialReason.OutsideShare, denied.Reason);
        }
        else
        {
            // A leading slash is read as relative to the share.
            var resolved = device.ResolveInShare(share, outside);
            Assert.True(device.IsSameOrUnder(resolved, device.NormalizePath(share.Root)));
        }
    }
}
