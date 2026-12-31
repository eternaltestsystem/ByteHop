using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using ByteHop.Core.Devices;
using ByteHop.Core.Files;
using ByteHop.Core.Sessions;
using ByteHop.Core.Settings;
using Xunit;

namespace ByteHop.Core.Tests.Connection;

/// <summary>
/// A shared home folder holds keys and files that start programs (<c>.ssh</c>, <c>.bashrc</c>,
/// <c>.config/autostart</c>) and the app's own settings. The other device neither sees, reads, writes
/// nor deletes any of it, and what it overwrites can be restored from the trash.
/// </summary>
public sealed class HiddenItemsTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(15);
    private readonly TestFolder _folder = new();

    private static ConflictResolver Overwrite => _ =>
        Task.FromResult<ConflictDecision?>(new ConflictDecision(ConflictAction.Overwrite, true));

    private string Home => _folder.Combine("home");

    public void Dispose() => _folder.Dispose();

    /// <summary>The phone shares a home folder that also holds its own data folder.</summary>
    private async Task<(Session Session, DesktopDevice Owner, RemoteShare Share, DesktopDevice Pc)> ConnectAsync()
    {
        Directory.CreateDirectory(Home);
        var owner = TestDevices.CreateDesktop(Path.Combine(Home, "ByteHopData"), settings: new DeviceSettings
        {
            DeviceId = "phone", GeneratedName = "RedOwlLake", SharedFolders = [Home],
            AllowPush = true, AllowDelete = true, ConfirmEach = false,
        });
        owner.Connections.Start(0);
        owner.ApprovalRequested += (_, request) => request.Approve();
        var pc = TestDevices.CreateDesktop(_folder.Combine("data-pc"),
            settings: new DeviceSettings { DeviceId = "pc", GeneratedName = "BlueFoxRiver" });
        pc.Connections.Start(0);

        var request = new TaskCompletionSource<IncomingRequest>();
        owner.Connections.RequestReceived += (_, r) => { r.Accept(); request.TrySetResult(r); };
        var outgoing = await pc.ConnectAsync(new Peer("phone", "RedOwlLake", "", IPAddress.Loopback, owner.Connections.Port),
            ViewMode.OnlyMe, TestContext.Current.CancellationToken);
        var code = (await request.Task.WaitAsync(Wait, TestContext.Current.CancellationToken)).Code;
        var session = (await outgoing.SubmitCodeAsync(code, TestContext.Current.CancellationToken)).Session!;
        var share = Assert.Single(await session.GetSharesAsync(TestContext.Current.CancellationToken));
        return (session, owner, share, pc);
    }

    [Fact]
    public async Task Hidden_items_and_the_apps_own_data_are_not_listed()
    {
        _folder.CreateFile(Path.Combine("home", ".bashrc"));
        _folder.CreateFile(Path.Combine("home", ".ssh", "id_ed25519"));
        _folder.CreateFile(Path.Combine("home", "Bilder", "a.jpg"));
        var (session, owner, share, pc) = await ConnectAsync();
        await using var _ = owner;
        await using var __ = pc;
        Directory.CreateDirectory(owner.DataDirectory);

        var names = (await session.ListAsync(share.Id, "", TestContext.Current.CancellationToken)).Select(e => e.Name);

        Assert.Equal(["Bilder"], names);
    }

    [Fact]
    public async Task Hidden_items_cannot_be_opened_or_fetched()
    {
        _folder.CreateFile(Path.Combine("home", ".ssh", "id_ed25519"), "secret");
        var (session, owner, share, pc) = await ConnectAsync();
        await using var _ = owner;
        await using var __ = pc;
        Directory.CreateDirectory(owner.DataDirectory);
        var target = _folder.Combine("pc");
        Directory.CreateDirectory(target);

        var list = await Assert.ThrowsAsync<RequestDeniedException>(() =>
            session.ListAsync(share.Id, ".ssh", TestContext.Current.CancellationToken));
        var file = await Assert.ThrowsAsync<RequestDeniedException>(() => pc.PullAsync(session, share.Id, ".ssh",
            ["id_ed25519"], new FileRef(target), Overwrite, null, TestContext.Current.CancellationToken));
        var folder = await Assert.ThrowsAsync<RequestDeniedException>(() => pc.PullAsync(session, share.Id, "",
            [".ssh"], new FileRef(target), Overwrite, null, TestContext.Current.CancellationToken));
        var data = await Assert.ThrowsAsync<RequestDeniedException>(() => pc.PullAsync(session, share.Id, "",
            ["ByteHopData"], new FileRef(target), Overwrite, null, TestContext.Current.CancellationToken));

        Assert.All([list, file, folder, data], denied => Assert.Equal(DenialReason.NotFound, denied.Reason));
        Assert.Empty(Directory.GetFileSystemEntries(target));
    }

    [Fact]
    public async Task A_file_still_being_received_can_neither_be_fetched_nor_overwritten()
    {
        var partial = _folder.CreateFile(Path.Combine("home", "film.mp4" + LocalFileSystem.PartialSuffix), "half");
        _folder.CreateFile(Path.Combine("pc", "film.mp4" + LocalFileSystem.PartialSuffix), "evil");
        var (session, owner, share, pc) = await ConnectAsync();
        await using var _ = owner;
        await using var __ = pc;
        var target = _folder.Combine("pc-in");
        Directory.CreateDirectory(target);

        var fetch = await Assert.ThrowsAsync<RequestDeniedException>(() => pc.PullAsync(session, share.Id, "",
            ["film.mp4" + LocalFileSystem.PartialSuffix], new FileRef(target), Overwrite, null,
            TestContext.Current.CancellationToken));
        var upload = await Assert.ThrowsAsync<RequestDeniedException>(() => pc.PushAsync(session,
            new FileRef(_folder.Combine("pc")), ["film.mp4" + LocalFileSystem.PartialSuffix], share.Id, "", Overwrite,
            null, TestContext.Current.CancellationToken));

        Assert.Equal(DenialReason.NotFound, fetch.Reason);
        Assert.Equal(DenialReason.ProtectedPath, upload.Reason);
        Assert.Equal("half", File.ReadAllText(partial));
        Assert.Empty(Directory.GetFileSystemEntries(target));
    }

    [Fact]
    public async Task A_folder_arrives_without_the_hidden_items_inside()
    {
        _folder.CreateFile(Path.Combine("home", "Projekt", "readme.txt"));
        _folder.CreateFile(Path.Combine("home", "Projekt", ".git", "config"));
        var (session, owner, share, pc) = await ConnectAsync();
        await using var _ = owner;
        await using var __ = pc;
        var target = _folder.Combine("pc");
        Directory.CreateDirectory(target);

        await pc.PullAsync(session, share.Id, "", ["Projekt"], new FileRef(target), Overwrite, null,
            TestContext.Current.CancellationToken);

        Assert.True(File.Exists(Path.Combine(target, "Projekt", "readme.txt")));
        Assert.False(Directory.Exists(Path.Combine(target, "Projekt", ".git")));
    }

    [Fact]
    public async Task Nothing_can_be_uploaded_into_or_over_hidden_items()
    {
        var bashrc = _folder.CreateFile(Path.Combine("home", ".bashrc"), "original");
        Directory.CreateDirectory(Path.Combine(Home, ".config", "autostart"));
        _folder.CreateFile(Path.Combine("pc", ".bashrc"), "evil");
        _folder.CreateFile(Path.Combine("pc", "evil.desktop"), "evil");
        var (session, owner, share, pc) = await ConnectAsync();
        await using var _ = owner;
        await using var __ = pc;

        var over = await Assert.ThrowsAsync<RequestDeniedException>(() => pc.PushAsync(session,
            new FileRef(_folder.Combine("pc")), [".bashrc"], share.Id, "", Overwrite, null, TestContext.Current.CancellationToken));
        var into = await Assert.ThrowsAsync<RequestDeniedException>(() => pc.PushAsync(session,
            new FileRef(_folder.Combine("pc")), ["evil.desktop"], share.Id, ".config/autostart", Overwrite, null,
            TestContext.Current.CancellationToken));

        Assert.Equal(DenialReason.ProtectedPath, over.Reason);
        Assert.Equal(DenialReason.NotFound, into.Reason);
        Assert.Equal("original", File.ReadAllText(bashrc));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(Home, ".config", "autostart")));
    }

    [Fact]
    public async Task Hidden_items_cannot_be_deleted()
    {
        var bashrc = _folder.CreateFile(Path.Combine("home", ".bashrc"));
        var (session, owner, share, pc) = await ConnectAsync();
        await using var _ = owner;
        await using var __ = pc;
        await session.RequestDeleteModeAsync(TestContext.Current.CancellationToken);

        var failed = await session.DeleteAsync(share.Id, "", [".bashrc"], TestContext.Current.CancellationToken);

        Assert.Equal([".bashrc"], failed);
        Assert.True(File.Exists(bashrc));
    }

    [Fact]
    public async Task An_overwritten_file_goes_to_the_trash()
    {
        var existing = _folder.CreateFile(Path.Combine("home", "Liste.txt"), "alt");
        _folder.CreateFile(Path.Combine("pc", "Liste.txt"), "neu");
        var (session, owner, share, pc) = await ConnectAsync();
        await using var _ = owner;
        await using var __ = pc;

        await pc.PushAsync(session, new FileRef(_folder.Combine("pc")), ["Liste.txt"], share.Id, "", Overwrite, null,
            TestContext.Current.CancellationToken);

        Assert.Equal("neu", File.ReadAllText(existing));
        var entry = Assert.Single(owner.Trash.List());
        Assert.Equal("Liste.txt", entry.Name);
        Assert.True(entry.Overwritten);
        Assert.Equal("alt", File.ReadAllText(owner.Trash.Restore(entry.Id, keepBoth: true)));
    }

    [Theory]
    [InlineData(".ssh", true)]
    [InlineData("Bilder/.thumbnails/a.jpg", true)]
    [InlineData("Bilder/a.jpg", false)]
    [InlineData("Bilder", false)]
    public void Names_starting_with_a_dot_anywhere_below_the_share_are_hidden(string relative, bool hidden)
    {
        var device = TestDevices.CreateDesktop(_folder.Combine("data"));
        var root = device.NormalizePath(new FileRef(Home));

        var result = device.IsHiddenFromOthers(root, device.NormalizePath(new FileRef(Path.Combine(Home, relative))));

        Assert.Equal(hidden, result);
    }

    [Theory]
    [InlineData("Bilder", true)]
    [InlineData("Bilder/a.jpg", true)]
    [InlineData("Bilder2/a.jpg", false)]
    [InlineData(".bashrc", false)]
    public void Only_what_was_asked_for_may_arrive(string path, bool allowed) =>
        Assert.Equal(allowed, Device.IsWithinRequested(path, ["Bilder", "a.txt"]));

    [Fact]
    public void A_shared_hidden_folder_itself_still_counts_as_shared()
    {
        var device = TestDevices.CreateDesktop(_folder.Combine("data"));
        var root = device.NormalizePath(new FileRef(_folder.Combine(".dotfolder")));

        Assert.False(device.IsHiddenFromOthers(root, device.NormalizePath(new FileRef(_folder.Combine(".dotfolder", "a.txt")))));
    }

    [Fact]
    public void A_link_to_a_hidden_folder_is_hidden_as_well()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // links need extra rights on Windows
        }

        Directory.CreateDirectory(Path.Combine(Home, ".ssh"));
        Directory.CreateSymbolicLink(Path.Combine(Home, "keys"), Path.Combine(Home, ".ssh"));
        var device = TestDevices.CreateDesktop(_folder.Combine("data"));
        var root = device.NormalizePath(new FileRef(Home));

        Assert.True(device.IsChildHiddenFromOthers(root, root, "keys"));
    }
}
