using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using ByteHop.Core.Devices;
using ByteHop.Core.Files;
using ByteHop.Core.Sessions;
using ByteHop.Core.Settings;
using Xunit;

namespace ByteHop.Core.Tests.Connection;

/// <summary>Previews of images for the file list of the other device.</summary>
public sealed class ThumbnailTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(15);
    private readonly TestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private async Task<(Session Session, DesktopDevice Owner, RemoteShare Share, DesktopDevice Pc, FakeMaker Maker)> ConnectAsync(
        ViewMode mode, Action<DeviceSettings>? configure = null)
    {
        var settings = new DeviceSettings
        {
            DeviceId = "phone", GeneratedName = "RedOwlLake", SharedFolders = [_folder.Combine("phone", "Bilder")],
        };
        configure?.Invoke(settings);
        var maker = new FakeMaker();
        var owner = TestDevices.CreateDesktop(_folder.Combine("data-phone"), settings: settings);
        owner.ThumbnailMaker = maker;
        owner.Connections.Start(0);
        var pc = TestDevices.CreateDesktop(_folder.Combine("data-pc"),
            settings: new DeviceSettings { DeviceId = "pc", GeneratedName = "BlueFoxRiver" });
        pc.Connections.Start(0);

        var request = new TaskCompletionSource<IncomingRequest>();
        owner.Connections.RequestReceived += (_, r) => { r.Accept(); request.TrySetResult(r); };
        var outgoing = await pc.ConnectAsync(new Peer("phone", "RedOwlLake", "", IPAddress.Loopback, owner.Connections.Port),
            mode, TestContext.Current.CancellationToken);
        var code = (await request.Task.WaitAsync(Wait, TestContext.Current.CancellationToken)).Code;
        var session = (await outgoing.SubmitCodeAsync(code, TestContext.Current.CancellationToken)).Session!;
        var share = Assert.Single(await session.GetSharesAsync(TestContext.Current.CancellationToken));
        return (session, owner, share, pc, maker);
    }

    [Fact]
    public async Task The_owner_sends_a_preview_without_asking_even_with_confirm_each()
    {
        TestImages.Write(_folder, "phone/Bilder/Urlaub/IMG_2041.JPG", TestImages.Jpeg(4000, 3000));
        var (session, owner, share, pc, maker) = await ConnectAsync(ViewMode.OnlyMe, s => s.ConfirmEach = true);
        await using var _ = owner;
        await using var __ = pc;
        var asked = false;
        owner.ApprovalRequested += (_, request) => { asked = true; request.Reject(); };

        var preview = await session.GetThumbnailAsync(share.Id, "Urlaub/IMG_2041.JPG", 72, TestContext.Current.CancellationToken);

        Assert.Equal([72, 0xFF], preview);
        Assert.False(asked);
    }

    [Fact]
    public async Task Other_files_and_paths_outside_the_share_get_no_preview()
    {
        _folder.CreateFile(Path.Combine("phone", "Bilder", "Notizen.txt"));
        _folder.CreateFile(Path.Combine("phone", "Bilder", "Video.mp4"));
        TestImages.Write(_folder, "phone/Foto.jpg", TestImages.Jpeg(640, 480));
        var (session, owner, share, pc, maker) = await ConnectAsync(ViewMode.OnlyMe);
        await using var _ = owner;
        await using var __ = pc;

        Assert.Null(await session.GetThumbnailAsync(share.Id, "Notizen.txt", 72, TestContext.Current.CancellationToken));
        Assert.Null(await session.GetThumbnailAsync(share.Id, "Video.mp4", 72, TestContext.Current.CancellationToken));
        Assert.Null(await session.GetThumbnailAsync(share.Id, "../Foto.jpg", 72, TestContext.Current.CancellationToken));
        Assert.Null(await session.GetThumbnailAsync(share.Id, "fehlt.jpg", 72, TestContext.Current.CancellationToken));
        Assert.Empty(maker.Edges);
    }

    [Fact]
    public async Task The_view_mode_also_hides_previews()
    {
        TestImages.Write(_folder, "pc/Bilder/a.png", TestImages.Png(640, 480));
        Directory.CreateDirectory(_folder.Combine("phone", "Bilder"));
        var (session, owner, share, pc, maker) = await ConnectAsync(ViewMode.OnlyMe);
        await using var _ = owner;
        await using var __ = pc;
        pc.Settings.SharedFolders = [_folder.Combine("pc", "Bilder")];
        pc.ThumbnailMaker = maker;
        var ownerSession = owner.Connections.ActiveSession!;

        Assert.Null(await ownerSession.GetThumbnailAsync("any", "a.png", 72, TestContext.Current.CancellationToken));
        Assert.Empty(maker.Edges);
    }

    [Fact]
    public async Task Edge_lengths_are_kept_within_limits()
    {
        TestImages.Write(_folder, "phone/Bilder/a.webp", TestImages.WebP(800, 600));
        var (session, owner, share, pc, maker) = await ConnectAsync(ViewMode.OnlyMe);
        await using var _ = owner;
        await using var __ = pc;

        await session.GetThumbnailAsync(share.Id, "a.webp", 100_000, TestContext.Current.CancellationToken);
        await session.GetThumbnailAsync(share.Id, "a.webp", 1, TestContext.Current.CancellationToken);

        Assert.Equal([256, 16], maker.Edges);
    }

    [Fact]
    public async Task An_image_claiming_too_many_pixels_or_an_endless_strip_is_never_decoded()
    {
        TestImages.Write(_folder, "phone/Bilder/bomb.png", TestImages.Png(60_000, 60_000));
        TestImages.Write(_folder, "phone/Bilder/strip.gif", TestImages.Gif(1, 60_000));
        TestImages.Write(_folder, "phone/Bilder/fake.jpg", "not an image"u8.ToArray());
        TestImages.Write(_folder, "phone/Bilder/ok.bmp", TestImages.Bmp(640, 480));
        var (session, owner, share, pc, maker) = await ConnectAsync(ViewMode.OnlyMe);
        await using var _ = owner;
        await using var __ = pc;

        foreach (var name in new[] { "bomb.png", "strip.gif", "fake.jpg" })
        {
            Assert.Null(await session.GetThumbnailAsync(share.Id, name, 72, TestContext.Current.CancellationToken));
        }

        Assert.Empty(maker.Edges); // nothing was handed to the decoder
        Assert.NotNull(await session.GetThumbnailAsync(share.Id, "ok.bmp", 72, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Only_computers_with_the_setting_and_a_maker_show_previews()
    {
        var device = TestDevices.CreateDesktop(_folder.Combine("data"));
        Assert.True(device.Settings.ShowThumbnails); // on by default
        Assert.False(device.ShowsThumbnails);         // no maker yet

        device.ThumbnailMaker = new FakeMaker();
        Assert.True(device.ShowsThumbnails);

        device.Settings.ShowThumbnails = false;
        Assert.False(device.ShowsThumbnails);
        Assert.True(Device.CanHaveThumbnail("IMG.JPEG"));
        Assert.False(Device.CanHaveThumbnail("IMG.HEIC"));
    }

    /// <summary>Returns the edge and the first byte of the image, so the test sees what was asked.</summary>
    private sealed class FakeMaker : IThumbnailMaker
    {
        public List<int> Edges { get; } = new();

        public async Task<byte[]?> MakeAsync(Stream image, int edge, CancellationToken cancellationToken)
        {
            Edges.Add(edge);
            var first = new byte[1];
            return await image.ReadAsync(first, cancellationToken) == 1 ? [(byte)edge, first[0]] : null;
        }
    }
}
