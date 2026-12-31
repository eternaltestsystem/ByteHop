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
/// System folders stay read-only for the other device: nothing is put into them or deleted from them,
/// whatever the requests say. Fetching from them still works.
/// </summary>
public sealed class ProtectionTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(15);
    private readonly TestFolder _folder = new();

    private static ConflictResolver Overwrite => _ =>
        Task.FromResult<ConflictDecision?>(new ConflictDecision(ConflictAction.Overwrite, true));

    public void Dispose() => _folder.Dispose();

    private async Task<(Session Session, SystemFolderDevice Owner, RemoteShare Share, DesktopDevice Pc)> ConnectAsync(
        string shared, params string[] systemFolders)
    {
        var owner = new SystemFolderDevice(new DeviceSettings
        {
            DeviceId = "phone", GeneratedName = "RedOwlLake", SharedFolders = [shared],
            AllowPush = true, AllowDelete = true, ConfirmEach = false,
        }, _folder.Combine("data-phone"), systemFolders);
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
    public async Task Nothing_can_be_uploaded_into_or_over_files_in_a_system_folder()
    {
        var system = _folder.Combine("phone", "System");
        _folder.CreateFile(Path.Combine("phone", "System", "config.ini"), "original");
        _folder.CreateFile(Path.Combine("pc", "config.ini"), "evil");
        _folder.CreateFile(Path.Combine("pc", "neu.txt"), "neu");
        var (session, owner, share, pc) = await ConnectAsync(system, system);
        await using var _ = owner;
        await using var __ = pc;

        var listing = await session.ListFolderAsync(share.Id, "", TestContext.Current.CancellationToken);
        var overwrite = await Assert.ThrowsAsync<RequestDeniedException>(() => pc.PushAsync(session,
            new FileRef(_folder.Combine("pc")), ["config.ini"], share.Id, "", Overwrite, null, TestContext.Current.CancellationToken));
        var add = await Assert.ThrowsAsync<RequestDeniedException>(() => pc.PushAsync(session,
            new FileRef(_folder.Combine("pc")), ["neu.txt"], share.Id, "", Overwrite, null, TestContext.Current.CancellationToken));

        Assert.True(listing.IsReadOnly);
        Assert.Equal(DenialReason.ProtectedPath, overwrite.Reason);
        Assert.Equal(DenialReason.ProtectedPath, add.Reason);
        Assert.Equal("original", File.ReadAllText(Path.Combine(system, "config.ini")));
        Assert.Equal(["config.ini"], Directory.GetFileSystemEntries(system).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Nothing_can_be_deleted_in_a_system_folder_even_in_delete_mode()
    {
        var system = _folder.Combine("phone", "System");
        var file = _folder.CreateFile(Path.Combine("phone", "System", "config.ini"));
        var (session, owner, share, pc) = await ConnectAsync(system, system);
        await using var _ = owner;
        await using var __ = pc;
        await session.RequestDeleteModeAsync(TestContext.Current.CancellationToken);

        var failed = await session.DeleteAsync(share.Id, "", ["config.ini"], TestContext.Current.CancellationToken);

        Assert.Equal(["config.ini"], failed);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task A_folder_holding_a_system_folder_is_not_deleted_and_nothing_goes_into_the_system_folder()
    {
        var shared = _folder.Combine("phone", "Speicher");
        var system = _folder.Combine("phone", "Speicher", "Ordner", "System");
        _folder.CreateFile(Path.Combine("phone", "Speicher", "Ordner", "System", "a.bin"));
        _folder.CreateFile(Path.Combine("pc", "x.txt"));
        var (session, owner, share, pc) = await ConnectAsync(shared, system);
        await using var _ = owner;
        await using var __ = pc;
        await session.RequestDeleteModeAsync(TestContext.Current.CancellationToken);

        var failed = await session.DeleteAsync(share.Id, "", ["Ordner"], TestContext.Current.CancellationToken);
        var push = await Assert.ThrowsAsync<RequestDeniedException>(() => pc.PushAsync(session,
            new FileRef(_folder.Combine("pc")), ["x.txt"], share.Id, "Ordner/System", Overwrite, null,
            TestContext.Current.CancellationToken));
        var outside = await session.ListFolderAsync(share.Id, "Ordner", TestContext.Current.CancellationToken);

        Assert.Equal(["Ordner"], failed);
        Assert.True(Directory.Exists(system));
        Assert.Equal(DenialReason.ProtectedPath, push.Reason);
        Assert.False(outside.IsReadOnly);
    }

    [Fact]
    public async Task Files_can_still_be_fetched_from_a_system_folder()
    {
        var system = _folder.Combine("phone", "System");
        _folder.CreateFile(Path.Combine("phone", "System", "config.ini"), "inhalt");
        var target = _folder.Combine("pc", "Ziel");
        Directory.CreateDirectory(target);
        var (session, owner, share, pc) = await ConnectAsync(system, system);
        await using var _ = owner;
        await using var __ = pc;

        await pc.PullAsync(session, share.Id, "", ["config.ini"], new FileRef(target), Overwrite, null,
            TestContext.Current.CancellationToken);

        Assert.Equal("inhalt", File.ReadAllText(Path.Combine(target, "config.ini")));
    }

    [Fact]
    public void Read_only_folders_are_system_folders_not_their_neighbours()
    {
        var system = _folder.Combine("System");
        Directory.CreateDirectory(system);
        Directory.CreateDirectory(_folder.Combine("Download"));
        var device = new SystemFolderDevice(new DeviceSettings { DeviceId = "x", GeneratedName = "X" },
            _folder.Combine("data"), system);

        Assert.True(device.IsReadOnlyFolder(new FileRef(system)));
        Assert.False(device.IsReadOnlyFolder(new FileRef(_folder.Combine("Download"))));
    }

    /// <summary>A desktop device whose system folders are given by the test, inside the test folder.</summary>
    private sealed class SystemFolderDevice : DesktopDevice
    {
        private readonly ProtectedPathList _protected;

        public SystemFolderDevice(DeviceSettings settings, string dataDirectory, params string[] systemFolders)
            : base(settings, dataDirectory: dataDirectory)
        {
            _protected = new ProtectedPathList(systemFolders.Select(f => Path.GetFullPath(f)), Comparison,
                Path.DirectorySeparatorChar);
        }

        private static StringComparison Comparison =>
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        public override FileRef NormalizePath(FileRef file) =>
            new(PathText.TrimEndSeparator(LocalFileSystem.ResolveLinks(Path.GetFullPath(file.Path)), Path.DirectorySeparatorChar));

        public override bool IsSameOrUnder(FileRef path, FileRef root) =>
            PathText.IsSameOrUnder(path.Path, root.Path, Comparison, Path.DirectorySeparatorChar);

        public override bool IsProtectedPath(FileRef file) => _protected.Contains(file.Path);

        public override void KeepAlive(bool active)
        {
        }
    }
}
