using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Threading.Tasks;
using ByteHop.Core.Activity;
using ByteHop.Core.Devices;
using ByteHop.Core.Files;
using ByteHop.Core.Sessions;
using ByteHop.Core.Settings;
using Xunit;

namespace ByteHop.Core.Tests.Connection;

/// <summary>Fetching, uploading, deleting and the delete mode between two paired devices.</summary>
public sealed class TransferTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(15);
    private readonly TestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private DesktopDevice NewDevice(string id, string name, Action<DeviceSettings>? configure = null, params string[] shared)
    {
        var settings = new DeviceSettings { DeviceId = id, GeneratedName = name, SharedFolders = shared.ToList() };
        configure?.Invoke(settings);
        var device = TestDevices.CreateDesktop(_folder.Combine("data-" + id), settings: settings);
        device.Connections.Start(0);
        return device;
    }

    private static async Task<(Session Initiator, Session Responder)> PairAsync(Device from, Device to, ViewMode mode)
    {
        var request = new TaskCompletionSource<IncomingRequest>();
        var responder = new TaskCompletionSource<Session>();
        to.Connections.RequestReceived += (_, r) => { r.Accept(); request.TrySetResult(r); };
        to.Connections.SessionStarted += (_, s) => responder.TrySetResult(s);
        var outgoing = await from.ConnectAsync(
            new Peer(to.Settings.DeviceId, to.Name, "", IPAddress.Loopback, to.Connections.Port), mode,
            TestContext.Current.CancellationToken);
        var code = (await request.Task.WaitAsync(Wait, TestContext.Current.CancellationToken)).Code;
        var result = await outgoing.SubmitCodeAsync(code, TestContext.Current.CancellationToken);
        Assert.Equal(CodeResultKind.Accepted, result.Kind);
        return (result.Session!, await responder.Task.WaitAsync(Wait, TestContext.Current.CancellationToken));
    }

    private static byte[] RandomBytes(int length)
    {
        var bytes = new byte[length];
        new Random(length).NextBytes(bytes);
        return bytes;
    }

    private string Write(string relative, byte[] content)
    {
        var path = _folder.Combine(relative.Split('/'));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return path;
    }

    private static ConflictResolver Always(ConflictAction action, List<ConflictInfo>? seen = null) => conflict =>
    {
        seen?.Add(conflict);
        return Task.FromResult<ConflictDecision?>(new ConflictDecision(action, ApplyToAll: false));
    };

    [Fact]
    public async Task Pull_fetches_files_and_whole_folders_after_the_owner_agrees()
    {
        var big = RandomBytes(2 * Device.FastChunkSize + 12345); // three pieces
        Write("phone/Bilder/Urlaub/IMG_2041.jpg", big);
        Write("phone/Bilder/Urlaub/Strand/b.txt", "abc"u8.ToArray());
        Directory.CreateDirectory(_folder.Combine("phone", "Bilder", "Leer"));
        Write("phone/Bilder/Notizen.txt", "notes"u8.ToArray());
        var target = _folder.Combine("pc", "Ziel");
        Directory.CreateDirectory(target);
        await using var pc = NewDevice("pc", "BlueFoxRiver");
        await using var phone = NewDevice("phone", "RedOwlLake", null, _folder.Combine("phone", "Bilder"));
        var asked = new List<ApprovalRequest>();
        phone.ApprovalRequested += (_, request) => { asked.Add(request); request.Approve(); };
        var (session, _) = await PairAsync(pc, phone, ViewMode.OnlyMe);
        var share = Assert.Single(await session.GetSharesAsync(TestContext.Current.CancellationToken));
        var reports = new List<TransferProgress>();

        var summary = await pc.PullAsync(session, share.Id, "", ["Urlaub", "Leer", "Notizen.txt"], new FileRef(target),
            Always(ConflictAction.Skip), new SyncProgress<TransferProgress>(reports.Add), TestContext.Current.CancellationToken);

        Assert.Equal(new TransferSummary(3, 0), summary);
        Assert.Equal(big, File.ReadAllBytes(Path.Combine(target, "Urlaub", "IMG_2041.jpg")));
        Assert.Equal("abc", File.ReadAllText(Path.Combine(target, "Urlaub", "Strand", "b.txt")));
        Assert.True(Directory.Exists(Path.Combine(target, "Leer")));
        Assert.Equal("notes", File.ReadAllText(Path.Combine(target, "Notizen.txt")));
        Assert.Empty(Directory.GetFiles(target, "*" + LocalFileSystem.PartialSuffix, SearchOption.AllDirectories));

        var request = Assert.Single(asked);
        Assert.Equal(ApprovalKind.Pull, request.Kind);
        var folder = request.Items.Single(i => i.Name == "Urlaub");
        Assert.Equal((true, 2, big.Length + 3L), (folder.IsFolder, folder.FileCount, folder.Size));
        Assert.Equal(big.Length + 3L + 5, reports[^1].TotalDone);
    }

    /// <summary>A drive mounted inside a shared folder brings its hidden trash along; it must not travel.</summary>
    [Fact]
    public async Task Pulling_a_folder_leaves_a_hidden_trash_inside_behind()
    {
        Write("phone/media/usb/Musik/a.mp3", "music"u8.ToArray());
        Write($"phone/media/usb/{TrashStore.VolumeFolderName}/id1/geheim.txt", "secret"u8.ToArray());
        var target = _folder.Combine("pc", "Ziel");
        Directory.CreateDirectory(target);
        await using var pc = NewDevice("pc", "BlueFoxRiver");
        await using var phone = NewDevice("phone", "RedOwlLake", s => s.ConfirmEach = false, _folder.Combine("phone", "media"));
        var (session, _) = await PairAsync(pc, phone, ViewMode.OnlyMe);
        var share = Assert.Single(await session.GetSharesAsync(TestContext.Current.CancellationToken));

        var summary = await pc.PullAsync(session, share.Id, "", ["usb"], new FileRef(target),
            Always(ConflictAction.Skip), null, TestContext.Current.CancellationToken);
        var direct = await Assert.ThrowsAsync<RequestDeniedException>(() => pc.PullAsync(session, share.Id, "usb",
            [TrashStore.VolumeFolderName], new FileRef(target), Always(ConflictAction.Skip), null,
            TestContext.Current.CancellationToken));

        Assert.Equal(new TransferSummary(1, 0), summary);
        Assert.Equal("music", File.ReadAllText(Path.Combine(target, "usb", "Musik", "a.mp3")));
        Assert.False(Directory.Exists(Path.Combine(target, "usb", TrashStore.VolumeFolderName)));
        Assert.Equal(DenialReason.NotFound, direct.Reason);
    }

    [Fact]
    public async Task Pull_is_refused_when_the_owner_says_no()
    {
        Write("phone/Bilder/a.txt", "a"u8.ToArray());
        var target = _folder.Combine("pc", "Ziel");
        Directory.CreateDirectory(target);
        await using var pc = NewDevice("pc", "BlueFoxRiver");
        await using var phone = NewDevice("phone", "RedOwlLake", null, _folder.Combine("phone", "Bilder"));
        phone.ApprovalRequested += (_, request) => request.Reject();
        var (session, _) = await PairAsync(pc, phone, ViewMode.OnlyMe);
        var share = Assert.Single(await session.GetSharesAsync(TestContext.Current.CancellationToken));

        var denied = await Assert.ThrowsAsync<RequestDeniedException>(() => pc.PullAsync(session, share.Id, "", ["a.txt"],
            new FileRef(target), Always(ConflictAction.Skip), null, TestContext.Current.CancellationToken));

        Assert.Equal(DenialReason.RejectedByUser, denied.Reason);
        Assert.Empty(Directory.GetFileSystemEntries(target));
    }

    [Theory]
    [InlineData(ConflictAction.Overwrite, "neu", null)]
    [InlineData(ConflictAction.Skip, "alt", null)]
    [InlineData(ConflictAction.KeepBoth, "alt", "neu")]
    public async Task Pull_asks_about_existing_names(ConflictAction action, string expected, string? copy)
    {
        Write("phone/Bilder/a.txt", "neu"u8.ToArray());
        var target = _folder.Combine("pc", "Ziel");
        Write("pc/Ziel/a.txt", "alt"u8.ToArray());
        await using var pc = NewDevice("pc", "BlueFoxRiver");
        await using var phone = NewDevice("phone", "RedOwlLake", s => s.ConfirmEach = false, _folder.Combine("phone", "Bilder"));
        var (session, _) = await PairAsync(pc, phone, ViewMode.OnlyMe);
        var share = Assert.Single(await session.GetSharesAsync(TestContext.Current.CancellationToken));
        var seen = new List<ConflictInfo>();

        await pc.PullAsync(session, share.Id, "", ["a.txt"], new FileRef(target), Always(action, seen), null,
            TestContext.Current.CancellationToken);

        Assert.Equal(("a.txt", 3L, 3L), (seen.Single().Name, seen.Single().ExistingSize, seen.Single().IncomingSize));
        Assert.Equal(expected, File.ReadAllText(Path.Combine(target, "a.txt")));
        Assert.Equal(copy, File.Exists(Path.Combine(target, "a (2).txt")) ? File.ReadAllText(Path.Combine(target, "a (2).txt")) : null);
    }

    [Fact]
    public async Task Push_needs_allow_push_on_the_other_device()
    {
        var source = Write("pc/Quelle/a.txt", "a"u8.ToArray());
        Directory.CreateDirectory(_folder.Combine("phone", "Download"));
        await using var pc = NewDevice("pc", "BlueFoxRiver");
        await using var phone = NewDevice("phone", "RedOwlLake", null, _folder.Combine("phone", "Download"));
        var (session, _) = await PairAsync(pc, phone, ViewMode.OnlyMe);
        var share = Assert.Single(await session.GetSharesAsync(TestContext.Current.CancellationToken));

        var denied = await Assert.ThrowsAsync<RequestDeniedException>(() => pc.PushAsync(session,
            new FileRef(Path.GetDirectoryName(source)!), ["a.txt"], share.Id, "", Always(ConflictAction.Skip), null,
            TestContext.Current.CancellationToken));

        Assert.Equal(DenialReason.PushNotAllowed, denied.Reason);
        Assert.False(session.OtherPermissions!.AllowPush);
    }

    [Fact]
    public async Task Push_uploads_folders_and_files_and_treats_existing_names_as_chosen()
    {
        var big = RandomBytes(Device.FastChunkSize + 7);
        Write("pc/Quelle/Urlaub/IMG.jpg", big);
        Write("pc/Quelle/Urlaub/Leer/leer.txt", []);
        Write("pc/Quelle/a.txt", "neu"u8.ToArray());
        Write("pc/Quelle/b.txt", "neu"u8.ToArray());
        Write("phone/Download/a.txt", "alt"u8.ToArray());
        Write("phone/Download/b.txt", "alt"u8.ToArray());
        await using var pc = NewDevice("pc", "BlueFoxRiver");
        await using var phone = NewDevice("phone", "RedOwlLake", s => { s.AllowPush = true; s.ConfirmEach = true; },
            _folder.Combine("phone", "Download"));
        var asked = new List<ApprovalRequest>();
        phone.ApprovalRequested += (_, request) => { asked.Add(request); request.Approve(); };
        var (session, _) = await PairAsync(pc, phone, ViewMode.OnlyMe);
        var share = Assert.Single(await session.GetSharesAsync(TestContext.Current.CancellationToken));
        ConflictResolver resolve = conflict => Task.FromResult<ConflictDecision?>(new ConflictDecision(
            conflict.Name == "a.txt" ? ConflictAction.Overwrite : ConflictAction.KeepBoth, false));

        var summary = await pc.PushAsync(session, new FileRef(_folder.Combine("pc", "Quelle")), ["Urlaub", "a.txt", "b.txt"],
            share.Id, "", resolve, null, TestContext.Current.CancellationToken);

        var download = _folder.Combine("phone", "Download");
        Assert.Equal(new TransferSummary(4, 0), summary);
        Assert.Equal(big, File.ReadAllBytes(Path.Combine(download, "Urlaub", "IMG.jpg")));
        Assert.True(File.Exists(Path.Combine(download, "Urlaub", "Leer", "leer.txt")));
        Assert.Equal("neu", File.ReadAllText(Path.Combine(download, "a.txt")));
        Assert.Equal("alt", File.ReadAllText(Path.Combine(download, "b.txt")));
        Assert.Equal("neu", File.ReadAllText(Path.Combine(download, "b (2).txt")));
        Assert.Empty(Directory.GetFiles(download, "*" + LocalFileSystem.PartialSuffix, SearchOption.AllDirectories));
        var request = Assert.Single(asked);
        Assert.Equal((ApprovalKind.Push, 1), (request.Kind, request.OverwriteCount));
    }

    [Fact]
    public async Task Delete_needs_the_delete_mode_which_the_owner_has_to_allow()
    {
        var victim = Write("phone/Download/weg.txt", "x"u8.ToArray());
        Write("phone/Download/bleibt.txt", "y"u8.ToArray());
        await using var pc = NewDevice("pc", "BlueFoxRiver");
        await using var phone = NewDevice("phone", "RedOwlLake", s => { s.AllowDelete = true; s.DeleteModeMinutes = 1; },
            _folder.Combine("phone", "Download"));
        var asked = new List<ApprovalKind>();
        phone.ApprovalRequested += (_, request) => { asked.Add(request.Kind); request.Approve(); };
        var (session, _) = await PairAsync(pc, phone, ViewMode.OnlyMe);
        var share = Assert.Single(await session.GetSharesAsync(TestContext.Current.CancellationToken));

        var early = await Assert.ThrowsAsync<RequestDeniedException>(() =>
            session.DeleteAsync(share.Id, "", ["weg.txt"], TestContext.Current.CancellationToken));
        var duration = await session.RequestDeleteModeAsync(TestContext.Current.CancellationToken);
        var failed = await session.DeleteAsync(share.Id, "", ["weg.txt"], TestContext.Current.CancellationToken);

        Assert.Equal(DenialReason.DeleteModeInactive, early.Reason);
        Assert.Equal(TimeSpan.FromMinutes(1), duration);
        Assert.Empty(failed);
        Assert.False(File.Exists(victim));
        Assert.True(File.Exists(_folder.Combine("phone", "Download", "bleibt.txt")));
        Assert.Equal([ApprovalKind.DeleteMode, ApprovalKind.Delete], asked);
    }

    [Fact]
    public async Task Ending_the_delete_mode_reaches_the_other_device_and_the_session_end_switches_it_off()
    {
        Directory.CreateDirectory(_folder.Combine("phone", "Download"));
        await using var pc = NewDevice("pc", "BlueFoxRiver");
        await using var phone = NewDevice("phone", "RedOwlLake", s => s.AllowDelete = true, _folder.Combine("phone", "Download"));
        phone.ApprovalRequested += (_, request) => request.Approve();
        var (session, phoneSession) = await PairAsync(pc, phone, ViewMode.OnlyMe);
        var changed = new TaskCompletionSource<TimeSpan>();
        session.OtherDeleteModeChanged += (_, remaining) => changed.TrySetResult(remaining);

        await session.RequestDeleteModeAsync(TestContext.Current.CancellationToken);
        Assert.True(phone.DeleteMode.IsActive);
        await phone.EndDeleteModeAsync();

        Assert.Equal(TimeSpan.Zero, await changed.Task.WaitAsync(Wait, TestContext.Current.CancellationToken));
        Assert.False(phone.DeleteMode.IsActive);

        await session.RequestDeleteModeAsync(TestContext.Current.CancellationToken);
        var ended = new TaskCompletionSource();
        phoneSession.Ended += (_, _) => ended.TrySetResult();
        await session.DisconnectAsync();
        await ended.Task.WaitAsync(Wait, TestContext.Current.CancellationToken);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.False(phone.DeleteMode.IsActive);
    }

    [Fact]
    public async Task Changed_permissions_reach_the_connected_device_at_once()
    {
        Directory.CreateDirectory(_folder.Combine("phone", "Download"));
        await using var pc = NewDevice("pc", "BlueFoxRiver");
        await using var phone = NewDevice("phone", "RedOwlLake", null, _folder.Combine("phone", "Download"));
        var (session, _) = await PairAsync(pc, phone, ViewMode.OnlyMe);
        await session.GetSharesAsync(TestContext.Current.CancellationToken);
        Assert.Equal(new RemotePermissions(false, false, true), session.OtherPermissions);
        var changed = new TaskCompletionSource<RemotePermissions>();
        session.OtherPermissionsChanged += (_, permissions) => changed.TrySetResult(permissions);

        phone.Settings.AllowPush = true;
        phone.Settings.AllowDelete = true;
        phone.Settings.ConfirmEach = false;
        await phone.PublishPermissionsAsync();

        var received = await changed.Task.WaitAsync(Wait, TestContext.Current.CancellationToken);
        Assert.Equal(new RemotePermissions(true, true, false), received);
        Assert.Equal(received, session.OtherPermissions);
    }

    [Fact]
    public async Task A_changed_share_reaches_the_connected_device_at_once()
    {
        Directory.CreateDirectory(_folder.Combine("phone", "Download"));
        Directory.CreateDirectory(_folder.Combine("phone", "DCIM"));
        await using var pc = NewDevice("pc", "BlueFoxRiver");
        await using var phone = NewDevice("phone", "RedOwlLake", null, _folder.Combine("phone", "Download"));
        var (session, _) = await PairAsync(pc, phone, ViewMode.OnlyMe);
        var before = await session.GetSharesAsync(TestContext.Current.CancellationToken);
        var changed = new TaskCompletionSource();
        session.OtherSharesChanged += (_, _) => changed.TrySetResult();

        phone.Settings.SharedFolders = [_folder.Combine("phone", "DCIM")];
        await phone.PublishSharesAsync();

        await changed.Task.WaitAsync(Wait, TestContext.Current.CancellationToken);
        var after = await session.GetSharesAsync(TestContext.Current.CancellationToken);
        Assert.Equal("Download", Assert.Single(before).Name);
        Assert.Equal("DCIM", Assert.Single(after).Name);
        var gone = await Assert.ThrowsAsync<RequestDeniedException>(() =>
            session.ListAsync(before[0].Id, "", TestContext.Current.CancellationToken));
        Assert.Equal(DenialReason.NotFound, gone.Reason);
    }

    [Fact]
    public async Task Switching_delete_off_ends_a_running_delete_mode()
    {
        Directory.CreateDirectory(_folder.Combine("phone", "Download"));
        await using var pc = NewDevice("pc", "BlueFoxRiver");
        await using var phone = NewDevice("phone", "RedOwlLake", s => s.AllowDelete = true, _folder.Combine("phone", "Download"));
        phone.ApprovalRequested += (_, request) => request.Approve();
        var (session, _) = await PairAsync(pc, phone, ViewMode.OnlyMe);
        await session.RequestDeleteModeAsync(TestContext.Current.CancellationToken);
        var ended = new TaskCompletionSource<TimeSpan>();
        session.OtherDeleteModeChanged += (_, remaining) => ended.TrySetResult(remaining);

        phone.Settings.AllowDelete = false;
        await phone.PublishPermissionsAsync();

        Assert.Equal(TimeSpan.Zero, await ended.Task.WaitAsync(Wait, TestContext.Current.CancellationToken));
        Assert.False(phone.DeleteMode.IsActive);
    }

    [Fact]
    public async Task The_delete_mode_needs_allow_delete()
    {
        Directory.CreateDirectory(_folder.Combine("phone", "Download"));
        await using var pc = NewDevice("pc", "BlueFoxRiver");
        await using var phone = NewDevice("phone", "RedOwlLake", null, _folder.Combine("phone", "Download"));
        phone.ApprovalRequested += (_, request) => request.Approve();
        var (session, _) = await PairAsync(pc, phone, ViewMode.OnlyMe);

        var denied = await Assert.ThrowsAsync<RequestDeniedException>(() =>
            session.RequestDeleteModeAsync(TestContext.Current.CancellationToken));

        Assert.Equal(DenialReason.DeleteNotAllowed, denied.Reason);
    }

    [Fact]
    public async Task Pieces_are_only_served_for_files_of_an_approved_transfer()
    {
        Write("phone/Bilder/a.txt", "a"u8.ToArray());
        Write("phone/Bilder/geheim.txt", "g"u8.ToArray());
        await using var pc = NewDevice("pc", "BlueFoxRiver");
        await using var phone = NewDevice("phone", "RedOwlLake", s => s.ConfirmEach = false, _folder.Combine("phone", "Bilder"));
        var (session, _) = await PairAsync(pc, phone, ViewMode.OnlyMe);
        var share = Assert.Single(await session.GetSharesAsync(TestContext.Current.CancellationToken));
        var transfer = await session.StartPullAsync(share.Id, "", ["a.txt"], TestContext.Current.CancellationToken);

        var unknown = await Assert.ThrowsAsync<RequestDeniedException>(() =>
            session.ReadAsync("bogus", "a.txt", 0, cancellationToken: TestContext.Current.CancellationToken));
        var other = await Assert.ThrowsAsync<RequestDeniedException>(() =>
            session.ReadAsync(transfer.Ticket, "geheim.txt", 0, cancellationToken: TestContext.Current.CancellationToken));
        var escape = await Assert.ThrowsAsync<RequestDeniedException>(() =>
            session.StartPullAsync(share.Id, "", ["../x"], TestContext.Current.CancellationToken));

        Assert.Equal(DenialReason.NotFound, unknown.Reason);
        Assert.Equal(DenialReason.OutsideShare, other.Reason);
        Assert.Equal(DenialReason.OutsideShare, escape.Reason);
        var piece = await session.ReadAsync(transfer.Ticket, "a.txt", 0, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("a"u8.ToArray(), piece.Data);
        Assert.Equal(SHA256.HashData("a"u8), piece.Hash); // the last piece carries the value of the whole file
    }

    [Fact]
    public async Task A_file_with_a_name_too_long_for_a_partial_file_arrives_under_a_shorter_name()
    {
        var longName = new string('a', 250) + ".txt"; // fits on disk, but not with the partial-file suffix
        Write("phone/Download/" + longName, "inhalt"u8.ToArray());
        await using var pc = NewDevice("pc", "BlueFoxRiver");
        await using var phone = NewDevice("phone", "RedOwlLake", s => s.ConfirmEach = false, _folder.Combine("phone", "Download"));
        var (session, _) = await PairAsync(pc, phone, ViewMode.OnlyMe);
        var share = Assert.Single(await session.GetSharesAsync(TestContext.Current.CancellationToken));
        var target = _folder.Combine("pc", "Ziel");
        Directory.CreateDirectory(target);

        var summary = await pc.PullAsync(session, share.Id, "", [longName], new FileRef(target), Always(ConflictAction.Overwrite),
            null, TestContext.Current.CancellationToken);

        Assert.Equal(new TransferSummary(1, 0), summary);
        var arrived = Assert.Single(Directory.GetFiles(target));
        Assert.EndsWith("~.txt", arrived);
        Assert.Equal("inhalt", File.ReadAllText(arrived));
    }

    [Fact]
    public async Task An_upload_named_to_look_like_another_type_arrives_with_the_trick_visible()
    {
        var inbox = _folder.Combine("phone", "Eingang");
        Directory.CreateDirectory(inbox);
        Write("pc/Rechnung\u202Efdp.exe", "MZ"u8.ToArray());
        await using var pc = NewDevice("pc", "BlueFoxRiver");
        await using var phone = NewDevice("phone", "RedOwlLake", s => { s.AllowPush = true; s.ConfirmEach = false; }, inbox);
        var (session, _) = await PairAsync(pc, phone, ViewMode.OnlyMe);
        var share = Assert.Single(await session.GetSharesAsync(TestContext.Current.CancellationToken));

        await pc.PushAsync(session, new FileRef(_folder.Combine("pc")), ["Rechnung\u202Efdp.exe"], share.Id, "",
            Always(ConflictAction.Overwrite), null, TestContext.Current.CancellationToken);

        Assert.Equal(["Rechnung_fdp.exe"], Directory.GetFiles(inbox).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Pieces_of_an_upload_taken_up_out_of_order_are_written_in_order()
    {
        var inbox = _folder.Combine("phone", "Eingang");
        Directory.CreateDirectory(inbox);
        var content = RandomBytes(2 * Device.FastChunkSize);
        await using var pc = NewDevice("pc", "BlueFoxRiver");
        await using var phone = NewDevice("phone", "RedOwlLake", s => { s.AllowPush = true; s.ConfirmEach = false; }, inbox);
        var (session, _) = await PairAsync(pc, phone, ViewMode.OnlyMe);
        var share = Assert.Single(await session.GetSharesAsync(TestContext.Current.CancellationToken));
        var transfer = await session.StartPushAsync(share.Id, "",
            [new TransferItem("b.bin", false, content.Length, DateTimeOffset.UtcNow)], TestContext.Current.CancellationToken);
        await session.CommitPushAsync(transfer.Ticket, [("b.bin", null)], TestContext.Current.CancellationToken);

        // The second half goes out first, as can happen with several pieces under way.
        var second = session.WriteAsync(transfer.Ticket, "b.bin", Device.FastChunkSize, content[Device.FastChunkSize..],
            last: true, hash: SHA256.HashData(content), cancellationToken: TestContext.Current.CancellationToken);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        await session.WriteAsync(transfer.Ticket, "b.bin", 0, content[..Device.FastChunkSize], last: false,
            cancellationToken: TestContext.Current.CancellationToken);
        await second;

        Assert.Equal(content, File.ReadAllBytes(Path.Combine(inbox, "b.bin")));
    }

    [Fact]
    public async Task An_approved_file_arrives_once_and_cannot_be_written_again_as_more_copies()
    {
        var inbox = _folder.Combine("phone", "Eingang");
        Directory.CreateDirectory(inbox);
        var content = RandomBytes(1000);
        await using var pc = NewDevice("pc", "BlueFoxRiver");
        await using var phone = NewDevice("phone", "RedOwlLake", s => { s.AllowPush = true; s.ConfirmEach = false; }, inbox);
        var (session, _) = await PairAsync(pc, phone, ViewMode.OnlyMe);
        var share = Assert.Single(await session.GetSharesAsync(TestContext.Current.CancellationToken));
        var transfer = await session.StartPushAsync(share.Id, "",
            [new TransferItem("a.bin", false, content.Length, DateTimeOffset.UtcNow)], TestContext.Current.CancellationToken);
        await session.CommitPushAsync(transfer.Ticket, [("a.bin", null)], TestContext.Current.CancellationToken);
        await session.WriteAsync(transfer.Ticket, "a.bin", 0, content, last: true, hash: SHA256.HashData(content),
            cancellationToken: TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<RequestDeniedException>(() => session.WriteAsync(transfer.Ticket, "a.bin", 0, content,
            last: true, hash: SHA256.HashData(content), cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(["a.bin"], Directory.GetFiles(inbox).Select(Path.GetFileName));
    }

    [Theory]
    [InlineData(10, false)] // more than announced
    [InlineData(4, true)]   // the last piece ends before the announced size
    public async Task An_upload_cannot_write_other_than_the_announced_size(int bytes, bool last)
    {
        var inbox = _folder.Combine("phone", "Eingang");
        Directory.CreateDirectory(inbox);
        await using var pc = NewDevice("pc", "BlueFoxRiver");
        await using var phone = NewDevice("phone", "RedOwlLake", s => { s.AllowPush = true; s.ConfirmEach = false; }, inbox);
        var (session, _) = await PairAsync(pc, phone, ViewMode.OnlyMe);
        var share = Assert.Single(await session.GetSharesAsync(TestContext.Current.CancellationToken));
        var transfer = await session.StartPushAsync(share.Id, "",
            [new TransferItem("klein.txt", false, 5, DateTimeOffset.UtcNow)], TestContext.Current.CancellationToken);
        await session.CommitPushAsync(transfer.Ticket, [("klein.txt", null)], TestContext.Current.CancellationToken);
        var data = RandomBytes(bytes);

        var denied = await Assert.ThrowsAsync<RequestDeniedException>(() => session.WriteAsync(transfer.Ticket, "klein.txt", 0,
            data, last, SHA256.HashData(data), TestContext.Current.CancellationToken));

        Assert.Equal(DenialReason.Corrupted, denied.Reason);
        Assert.Empty(Directory.GetFiles(inbox));
    }

    [Fact]
    public async Task Many_requests_at_once_are_all_answered()
    {
        Write("phone/Download/a.txt", "a"u8.ToArray());
        await using var pc = NewDevice("pc", "BlueFoxRiver");
        await using var phone = NewDevice("phone", "RedOwlLake", null, _folder.Combine("phone", "Download"));
        var (session, _) = await PairAsync(pc, phone, ViewMode.OnlyMe);
        var share = Assert.Single(await session.GetSharesAsync(TestContext.Current.CancellationToken));

        // More than are answered side by side: the rest wait in the connection and come next.
        var listings = await Task.WhenAll(Enumerable.Range(0, 60)
            .Select(_ => session.ListAsync(share.Id, "", TestContext.Current.CancellationToken)));

        Assert.All(listings, entries => Assert.Equal("a.txt", Assert.Single(entries).Name));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Devices_of_older_versions_still_exchange_files_with_small_pieces_in_the_json(bool push)
    {
        var content = RandomBytes(3 * Device.TransferChunkSize + 99);
        var inbox = _folder.Combine("phone", "Eingang");
        Directory.CreateDirectory(inbox);
        Write(push ? "pc/Quelle/alt.bin" : "phone/Eingang/alt.bin", content);
        await using var pc = NewDevice("pc", "BlueFoxRiver");
        await using var phone = NewDevice("phone", "RedOwlLake", s => { s.AllowPush = true; s.ConfirmEach = false; }, inbox);
        pc.Connections.OffersRawPieces = false;
        phone.Connections.OffersRawPieces = false;
        var (session, other) = await PairAsync(pc, phone, ViewMode.OnlyMe);
        var share = Assert.Single(await session.GetSharesAsync(TestContext.Current.CancellationToken));
        var target = _folder.Combine("pc", "Ziel");
        Directory.CreateDirectory(target);

        if (push)
        {
            await pc.PushAsync(session, new FileRef(_folder.Combine("pc", "Quelle")), ["alt.bin"], share.Id, "",
                Always(ConflictAction.Overwrite), null, TestContext.Current.CancellationToken);
        }
        else
        {
            await pc.PullAsync(session, share.Id, "", ["alt.bin"], new FileRef(target), Always(ConflictAction.Overwrite),
                null, TestContext.Current.CancellationToken);
        }

        Assert.False(session.FastPieces || other.FastPieces);
        Assert.Equal(content, File.ReadAllBytes(push ? Path.Combine(inbox, "alt.bin") : Path.Combine(target, "alt.bin")));
    }

    [Fact]
    public async Task Pieces_follow_each_other_without_waiting_for_delayed_acknowledgements()
    {
        // 64 pieces of 1 MB one after the other, as with devices of older versions. With Nagle's algorithm each
        // piece waited some 40 ms for the network stack, 2.6 s in all; without it, they take a fraction of that.
        Write("phone/Download/gross.bin", RandomBytes(64 * Device.TransferChunkSize));
        await using var pc = NewDevice("pc", "BlueFoxRiver");
        await using var phone = NewDevice("phone", "RedOwlLake", s => s.ConfirmEach = false, _folder.Combine("phone", "Download"));
        pc.Connections.OffersRawPieces = false;
        phone.Connections.OffersRawPieces = false;
        var (session, _) = await PairAsync(pc, phone, ViewMode.OnlyMe);
        var share = Assert.Single(await session.GetSharesAsync(TestContext.Current.CancellationToken));
        var target = _folder.Combine("pc", "Ziel");
        Directory.CreateDirectory(target);
        var clock = System.Diagnostics.Stopwatch.StartNew();

        await pc.PullAsync(session, share.Id, "", ["gross.bin"], new FileRef(target), Always(ConflictAction.Overwrite),
            null, TestContext.Current.CancellationToken);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1.3), $"took {clock.Elapsed.TotalSeconds:0.00} s");
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("sub/../../evil.txt")]
    [InlineData("..\\evil.txt")]
    [InlineData("/evil.txt")]
    [InlineData(".bashrc")]
    public async Task A_forged_upload_path_writes_nothing_outside_the_share(string forged)
    {
        var inbox = _folder.Combine("phone", "Eingang");
        Directory.CreateDirectory(inbox);
        await using var pc = NewDevice("pc", "BlueFoxRiver");
        await using var phone = NewDevice("phone", "RedOwlLake", s => { s.AllowPush = true; s.ConfirmEach = false; }, inbox);
        var (session, _) = await PairAsync(pc, phone, ViewMode.OnlyMe);
        var share = Assert.Single(await session.GetSharesAsync(TestContext.Current.CancellationToken));
        var before = Directory.GetFileSystemEntries(_folder.Path, "*", SearchOption.AllDirectories).Length;

        // Sent straight as a request, as a modified app would, past the app's own checks.
        RequestDeniedException? denied = null;
        try
        {
            var transfer = await session.StartPushAsync(share.Id, "",
                [new TransferItem(forged, false, 4, DateTimeOffset.UtcNow)], TestContext.Current.CancellationToken);
            await session.CommitPushAsync(transfer.Ticket, [(forged, null)], TestContext.Current.CancellationToken);
            await session.WriteAsync(transfer.Ticket, forged, 0, "evil"u8.ToArray(), last: true,
                hash: SHA256.HashData("evil"u8), cancellationToken: TestContext.Current.CancellationToken);
        }
        catch (RequestDeniedException e)
        {
            denied = e;
        }

        var outside = Directory.GetFiles(_folder.Path, "*", SearchOption.AllDirectories)
            .Where(f => !f.StartsWith(inbox + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                        && !f.Contains("data-", StringComparison.Ordinal))
            .ToList();
        Assert.DoesNotContain(outside, f => Path.GetFileName(f) is "evil.txt" or ".bashrc");
        Assert.Empty(Directory.GetFiles(inbox, ".bashrc", SearchOption.AllDirectories));
        if (denied is null)
        {
            // "/evil.txt" is read as relative to the share: it may land inside it, nowhere else.
            Assert.Equal("/evil.txt", forged);
            Assert.True(File.Exists(Path.Combine(inbox, "evil.txt")));
        }
    }

    [Fact]
    public async Task Pieces_for_a_path_outside_the_approved_upload_are_refused()
    {
        var inbox = _folder.Combine("phone", "Eingang");
        Directory.CreateDirectory(inbox);
        await using var pc = NewDevice("pc", "BlueFoxRiver");
        await using var phone = NewDevice("phone", "RedOwlLake", s => { s.AllowPush = true; s.ConfirmEach = false; }, inbox);
        var (session, _) = await PairAsync(pc, phone, ViewMode.OnlyMe);
        var share = Assert.Single(await session.GetSharesAsync(TestContext.Current.CancellationToken));
        var transfer = await session.StartPushAsync(share.Id, "",
            [new TransferItem("a.txt", false, 4, DateTimeOffset.UtcNow)], TestContext.Current.CancellationToken);
        await session.CommitPushAsync(transfer.Ticket, [("a.txt", null)], TestContext.Current.CancellationToken);

        var denied = await Assert.ThrowsAsync<RequestDeniedException>(() => session.WriteAsync(transfer.Ticket,
            "../b.txt", 0, "evil"u8.ToArray(), last: true, hash: SHA256.HashData("evil"u8),
            cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(DenialReason.OutsideShare, denied.Reason);
        Assert.False(File.Exists(_folder.Combine("phone", "b.txt")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_upload_that_arrives_different_is_thrown_away(bool withoutHash)
    {
        var inbox = _folder.Combine("phone", "Eingang");
        Directory.CreateDirectory(inbox);
        await using var pc = NewDevice("pc", "BlueFoxRiver");
        await using var phone = NewDevice("phone", "RedOwlLake", s => { s.AllowPush = true; s.ConfirmEach = false; }, inbox);
        var (session, _) = await PairAsync(pc, phone, ViewMode.OnlyMe);
        var share = Assert.Single(await session.GetSharesAsync(TestContext.Current.CancellationToken));
        var transfer = await session.StartPushAsync(share.Id, "",
            [new TransferItem("a.txt", false, 5, DateTimeOffset.UtcNow)], TestContext.Current.CancellationToken);
        await session.CommitPushAsync(transfer.Ticket, [("a.txt", null)], TestContext.Current.CancellationToken);
        await session.WriteAsync(transfer.Ticket, "a.txt", 0, "hel"u8.ToArray(), last: false,
            cancellationToken: TestContext.Current.CancellationToken);

        var denied = await Assert.ThrowsAsync<RequestDeniedException>(() => session.WriteAsync(transfer.Ticket, "a.txt", 3,
            "lo"u8.ToArray(), last: true, withoutHash ? null : SHA256.HashData("hallo"u8), TestContext.Current.CancellationToken));

        Assert.Equal(DenialReason.Corrupted, denied.Reason);
        Assert.Empty(Directory.GetFileSystemEntries(inbox)); // neither the file nor its partial copy
        var entry = Assert.Single(phone.Log.Query(new ActivityFilter { Actions = [ActivityAction.Push] }).Items);
        Assert.Equal((ActivityResult.Failed, nameof(DenialReason.Corrupted)), (entry.Result, entry.Detail));
    }

    [Fact]
    public async Task An_upload_with_the_right_value_arrives()
    {
        var inbox = _folder.Combine("phone", "Eingang");
        Directory.CreateDirectory(inbox);
        await using var pc = NewDevice("pc", "BlueFoxRiver");
        await using var phone = NewDevice("phone", "RedOwlLake", s => { s.AllowPush = true; s.ConfirmEach = false; }, inbox);
        var (session, _) = await PairAsync(pc, phone, ViewMode.OnlyMe);
        var share = Assert.Single(await session.GetSharesAsync(TestContext.Current.CancellationToken));
        var transfer = await session.StartPushAsync(share.Id, "",
            [new TransferItem("a.txt", false, 5, DateTimeOffset.UtcNow)], TestContext.Current.CancellationToken);
        await session.CommitPushAsync(transfer.Ticket, [("a.txt", null)], TestContext.Current.CancellationToken);

        await session.WriteAsync(transfer.Ticket, "a.txt", 0, "hel"u8.ToArray(), last: false,
            cancellationToken: TestContext.Current.CancellationToken);
        await session.WriteAsync(transfer.Ticket, "a.txt", 3, "lo"u8.ToArray(), last: true, SHA256.HashData("hello"u8),
            TestContext.Current.CancellationToken);

        Assert.Equal("hello", File.ReadAllText(Path.Combine(inbox, "a.txt")));
    }

    [Fact]
    public async Task A_file_changed_while_it_is_fetched_is_thrown_away()
    {
        var path = Write("phone/Bilder/a.txt", "vorher"u8.ToArray());
        var target = _folder.Combine("pc", "Ziel");
        Directory.CreateDirectory(target);
        Write("pc/Ziel/a.txt", "alt"u8.ToArray()); // the question about the existing name comes before the reading
        await using var pc = NewDevice("pc", "BlueFoxRiver");
        await using var phone = NewDevice("phone", "RedOwlLake", s => s.ConfirmEach = false, _folder.Combine("phone", "Bilder"));
        var (session, _) = await PairAsync(pc, phone, ViewMode.OnlyMe);
        var share = Assert.Single(await session.GetSharesAsync(TestContext.Current.CancellationToken));
        ConflictResolver changeTheSource = _ =>
        {
            File.WriteAllText(path, "nachher, länger");
            return Task.FromResult<ConflictDecision?>(new ConflictDecision(ConflictAction.KeepBoth, false));
        };

        var denied = await Assert.ThrowsAsync<RequestDeniedException>(() => pc.PullAsync(session, share.Id, "", ["a.txt"],
            new FileRef(target), changeTheSource, null, TestContext.Current.CancellationToken));

        Assert.Equal(DenialReason.ChangedDuringTransfer, denied.Reason);
        Assert.Equal(["a.txt"], Directory.GetFileSystemEntries(target).Select(Path.GetFileName));
        var entry = Assert.Single(pc.Log.Query(new ActivityFilter { Actions = [ActivityAction.Pull] }).Items);
        Assert.Equal(ActivityResult.Failed, entry.Result);
    }

    [Fact]
    public async Task A_file_changed_while_it_is_uploaded_is_not_finished()
    {
        var path = Write("pc/Fotos/a.txt", "vorher"u8.ToArray());
        var inbox = _folder.Combine("phone", "Eingang");
        Write("phone/Eingang/a.txt", "alt"u8.ToArray());
        await using var pc = NewDevice("pc", "BlueFoxRiver");
        await using var phone = NewDevice("phone", "RedOwlLake", s => { s.AllowPush = true; s.ConfirmEach = false; }, inbox);
        var (session, _) = await PairAsync(pc, phone, ViewMode.OnlyMe);
        var share = Assert.Single(await session.GetSharesAsync(TestContext.Current.CancellationToken));
        ConflictResolver changeTheSource = _ =>
        {
            File.WriteAllText(path, "nachher, länger");
            return Task.FromResult<ConflictDecision?>(new ConflictDecision(ConflictAction.KeepBoth, false));
        };

        var denied = await Assert.ThrowsAsync<RequestDeniedException>(() => pc.PushAsync(session,
            new FileRef(_folder.Combine("pc", "Fotos")), ["a.txt"], share.Id, "", changeTheSource, null,
            TestContext.Current.CancellationToken));

        Assert.Equal(DenialReason.ChangedDuringTransfer, denied.Reason);
        Assert.Equal(["a.txt"], Directory.GetFileSystemEntries(inbox).Select(Path.GetFileName));
        Assert.Equal("alt", File.ReadAllText(Path.Combine(inbox, "a.txt")));
    }

    /// <summary>Reports synchronously, unlike <see cref="Progress{T}"/>, so the test sees every report.</summary>
    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
