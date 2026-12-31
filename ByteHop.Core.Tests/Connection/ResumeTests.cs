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

/// <summary>
/// A transfer that breaks off because the connection ends is continued with the next connection:
/// files done stay done, the half-written file continues where it stopped.
/// </summary>
public sealed class ResumeTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(15);

    /// <summary>More pieces than are under way at once, so a break leaves part of the file behind.</summary>
    private static readonly int BigSize = (Device.PiecesInFlight + 2) * Device.FastChunkSize + Device.FastChunkSize / 2;
    private static readonly ConflictResolver NoConflicts =
        _ => throw new InvalidOperationException("No conflict expected.");

    private readonly TestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private DesktopDevice NewDevice(string id, string name, Action<DeviceSettings>? configure = null, params string[] shared)
    {
        var settings = new DeviceSettings { DeviceId = id, GeneratedName = name, SharedFolders = shared.ToList(), ConfirmEach = false };
        configure?.Invoke(settings);
        var device = TestDevices.CreateDesktop(_folder.Combine("data-" + id), settings: settings);
        device.Connections.Start(0);
        return device;
    }

    private static async Task<(Session Initiator, Session Responder)> PairAsync(Device from, Device to)
    {
        var request = new TaskCompletionSource<IncomingRequest>();
        var responder = new TaskCompletionSource<Session>();
        EventHandler<IncomingRequest> onRequest = (_, r) => { r.Accept(); request.TrySetResult(r); };
        EventHandler<Session> onSession = (_, s) => responder.TrySetResult(s);
        to.Connections.RequestReceived += onRequest;
        to.Connections.SessionStarted += onSession;
        try
        {
            var outgoing = await from.ConnectAsync(
                new Peer(to.Settings.DeviceId, to.Name, "", IPAddress.Loopback, to.Connections.Port), ViewMode.Mutual,
                TestContext.Current.CancellationToken);
            var code = (await request.Task.WaitAsync(Wait, TestContext.Current.CancellationToken)).Code;
            var result = await outgoing.SubmitCodeAsync(code, TestContext.Current.CancellationToken);
            Assert.Equal(CodeResultKind.Accepted, result.Kind);
            return (result.Session!, await responder.Task.WaitAsync(Wait, TestContext.Current.CancellationToken));
        }
        finally
        {
            to.Connections.RequestReceived -= onRequest;
            to.Connections.SessionStarted -= onSession;
        }
    }

    private static async Task EndedAsync(Session session)
    {
        var ended = new TaskCompletionSource();
        session.Ended += (_, _) => ended.TrySetResult();
        if (session.IsActive)
        {
            await ended.Task.WaitAsync(Wait, TestContext.Current.CancellationToken);
        }
    }

    private byte[] Write(string relative, int length, int seed = 1)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        var path = _folder.Combine(relative.Split('/'));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        return bytes;
    }

    /// <summary>Ends the connection from the other side as soon as the first piece of gross.bin went through.</summary>
    private static IProgress<TransferProgress> BreakAfterFirstPiece(Session other) => new SyncProgress<TransferProgress>(p =>
    {
        if (p.FileName == "gross.bin" && p.FileDone >= Device.FastChunkSize && other.IsActive)
        {
            other.DisconnectAsync().GetAwaiter().GetResult();
        }
    });

    private string Target(params string[] parts) => _folder.Combine(["pc", "Ziel", .. parts]);

    private async Task<(DesktopDevice Pc, DesktopDevice Phone, byte[] Big)> BreakOffAPullAsync()
    {
        Write("phone/Bilder/eins.txt", 10, 1);
        var big = Write("phone/Bilder/gross.bin", BigSize, 2);
        Write("phone/Bilder/drei.txt", 30, 3);
        Directory.CreateDirectory(Target());
        var pc = NewDevice("pc", "BlueFoxRiver");
        var phone = NewDevice("phone", "RedOwlLake", null, _folder.Combine("phone", "Bilder"));
        var (session, phoneSession) = await PairAsync(pc, phone);
        var share = Assert.Single(await session.GetSharesAsync(TestContext.Current.CancellationToken));

        await Assert.ThrowsAnyAsync<Exception>(() => pc.PullAsync(session, share.Id, "", ["eins.txt", "gross.bin", "drei.txt"],
            new FileRef(Target()), NoConflicts, BreakAfterFirstPiece(phoneSession), TestContext.Current.CancellationToken));
        await EndedAsync(session);
        return (pc, phone, big);
    }

    [Fact]
    public async Task A_fetch_that_broke_off_continues_where_it_stopped()
    {
        var (pc, phone, big) = await BreakOffAPullAsync();
        await using var _ = pc;
        await using var __ = phone;

        var pending = Assert.Single(pc.PendingTransfersWith(new Peer("phone", "", "", IPAddress.Loopback, 0)));
        Assert.Equal((TransferDirection.Pull, 3, 1), (pending.Direction, pending.TotalFiles, pending.DoneFiles));
        Assert.Equal(["gross.bin", "drei.txt"], pending.Remaining);
        var partial = Assert.IsType<PendingFile>(pending.Partial);
        var arrived = new FileInfo(partial.PartialPath).Length;
        Assert.InRange(arrived, Device.FastChunkSize, BigSize - 1);
        Assert.True(File.Exists(Target("eins.txt")));
        Assert.False(File.Exists(Target("gross.bin")));

        var (session, _) = await PairAsync(pc, phone);
        var reports = new List<TransferProgress>();
        var summary = await pc.ResumeAsync(session, pending, NoConflicts, new SyncProgress<TransferProgress>(reports.Add),
            TestContext.Current.CancellationToken);

        Assert.Equal(new TransferSummary(2, 0), summary);
        Assert.Equal(big, File.ReadAllBytes(Target("gross.bin")));
        Assert.Equal(30, new FileInfo(Target("drei.txt")).Length);
        Assert.Equal(arrived, reports.First(r => r.FileName == "gross.bin").FileDone); // nothing fetched twice
        Assert.Empty(pc.Journal.PendingWith("phone"));
        Assert.Empty(Directory.GetFiles(Target(), "*" + LocalFileSystem.PartialSuffix));
    }

    [Fact]
    public async Task An_upload_that_broke_off_continues_where_it_stopped()
    {
        Write("pc/Fotos/eins.txt", 10, 1);
        var big = Write("pc/Fotos/gross.bin", BigSize, 2);
        Write("pc/Fotos/drei.txt", 30, 3);
        var inbox = _folder.Combine("phone", "Eingang");
        Directory.CreateDirectory(inbox);
        await using var pc = NewDevice("pc", "BlueFoxRiver");
        await using var phone = NewDevice("phone", "RedOwlLake", s => s.AllowPush = true, inbox);
        var (session, phoneSession) = await PairAsync(pc, phone);
        var share = Assert.Single(await session.GetSharesAsync(TestContext.Current.CancellationToken));
        var source = new FileRef(_folder.Combine("pc", "Fotos"));

        await Assert.ThrowsAnyAsync<Exception>(() => pc.PushAsync(session, source, ["eins.txt", "gross.bin", "drei.txt"],
            share.Id, "", NoConflicts, BreakAfterFirstPiece(phoneSession), TestContext.Current.CancellationToken));
        await EndedAsync(session);

        var pending = Assert.Single(pc.Journal.PendingWith("phone"));
        Assert.Equal(["gross.bin", "drei.txt"], pending.Remaining);
        var arrived = new FileInfo(Path.Combine(inbox, "gross.bin" + LocalFileSystem.PartialSuffix)).Length;
        Assert.InRange(arrived, Device.FastChunkSize, BigSize - 1);

        var (again, _) = await PairAsync(pc, phone);
        var reports = new List<TransferProgress>();
        var summary = await pc.ResumeAsync(again, pending, NoConflicts, new SyncProgress<TransferProgress>(reports.Add),
            TestContext.Current.CancellationToken);

        Assert.Equal(new TransferSummary(2, 0), summary);
        Assert.Equal(big, File.ReadAllBytes(Path.Combine(inbox, "gross.bin")));
        Assert.Equal(arrived, reports.First(r => r.FileName == "gross.bin").FileDone); // the rest only
        Assert.Empty(pc.Journal.PendingWith("phone"));
        Assert.Empty(Directory.GetFiles(inbox, "*" + LocalFileSystem.PartialSuffix));
    }

    [Fact]
    public async Task Cancelling_leaves_nothing_to_continue()
    {
        Write("phone/Bilder/gross.bin", BigSize, 2);
        Directory.CreateDirectory(Target());
        await using var pc = NewDevice("pc", "BlueFoxRiver");
        await using var phone = NewDevice("phone", "RedOwlLake", null, _folder.Combine("phone", "Bilder"));
        var (session, _) = await PairAsync(pc, phone);
        var share = Assert.Single(await session.GetSharesAsync(TestContext.Current.CancellationToken));
        using var cancel = new CancellationTokenSource();
        var progress = new SyncProgress<TransferProgress>(p =>
        {
            if (p.FileDone >= Device.FastChunkSize)
            {
                cancel.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pc.PullAsync(session, share.Id, "", ["gross.bin"],
            new FileRef(Target()), NoConflicts, progress, cancel.Token));

        Assert.True(session.IsActive);
        Assert.Empty(pc.Journal.PendingWith("phone"));
        Assert.Empty(Directory.GetFileSystemEntries(Target()));
    }

    [Fact]
    public async Task Discarding_deletes_the_half_written_file()
    {
        var (pc, phone, _) = await BreakOffAPullAsync();
        await using var _1 = pc;
        await using var _2 = phone;
        var pending = Assert.Single(pc.Journal.PendingWith("phone"));

        pc.DiscardPendingTransfer(pending);

        Assert.Empty(pc.Journal.PendingWith("phone"));
        Assert.False(File.Exists(pending.Partial!.PartialPath));
    }

    [Fact]
    public async Task A_changed_source_starts_over_and_a_deleted_one_is_left_out()
    {
        var (pc, phone, _) = await BreakOffAPullAsync();
        await using var _1 = pc;
        await using var _2 = phone;
        var pending = Assert.Single(pc.Journal.PendingWith("phone"));
        var changed = Write("phone/Bilder/gross.bin", BigSize + 7, 9);
        File.Delete(_folder.Combine("phone", "Bilder", "drei.txt"));

        var (session, _) = await PairAsync(pc, phone);
        var reports = new List<TransferProgress>();
        var summary = await pc.ResumeAsync(session, pending, NoConflicts, new SyncProgress<TransferProgress>(reports.Add),
            TestContext.Current.CancellationToken);

        Assert.Equal(new TransferSummary(1, 0), summary);
        Assert.Equal(changed, File.ReadAllBytes(Target("gross.bin")));
        Assert.Equal(0, reports.First(r => r.FileName == "gross.bin").FileDone);
        Assert.Empty(pc.Journal.PendingWith("phone"));
    }

    [Fact]
    public async Task A_fetch_whose_earlier_part_got_damaged_is_thrown_away()
    {
        var (pc, phone, _) = await BreakOffAPullAsync();
        await using var _1 = pc;
        await using var _2 = phone;
        var pending = Assert.Single(pc.Journal.PendingWith("phone"));
        Damage(pending.Partial!.PartialPath);

        var (session, _) = await PairAsync(pc, phone);
        var denied = await Assert.ThrowsAsync<RequestDeniedException>(() => pc.ResumeAsync(session, pending, NoConflicts,
            null, TestContext.Current.CancellationToken));

        Assert.Equal(DenialReason.Corrupted, denied.Reason);
        Assert.False(File.Exists(Target("gross.bin")));
        Assert.False(File.Exists(pending.Partial.PartialPath)); // not kept: continuing would keep the damage
        Assert.Empty(pc.Journal.PendingWith("phone"));
    }

    [Fact]
    public async Task An_upload_whose_earlier_part_got_damaged_is_thrown_away()
    {
        Write("pc/Fotos/gross.bin", BigSize, 2);
        var inbox = _folder.Combine("phone", "Eingang");
        Directory.CreateDirectory(inbox);
        await using var pc = NewDevice("pc", "BlueFoxRiver");
        await using var phone = NewDevice("phone", "RedOwlLake", s => s.AllowPush = true, inbox);
        var (session, phoneSession) = await PairAsync(pc, phone);
        var share = Assert.Single(await session.GetSharesAsync(TestContext.Current.CancellationToken));
        var source = new FileRef(_folder.Combine("pc", "Fotos"));
        await Assert.ThrowsAnyAsync<Exception>(() => pc.PushAsync(session, source, ["gross.bin"],
            share.Id, "", NoConflicts, BreakAfterFirstPiece(phoneSession), TestContext.Current.CancellationToken));
        await EndedAsync(session);
        var pending = Assert.Single(pc.Journal.PendingWith("phone"));
        var partial = Path.Combine(inbox, "gross.bin" + LocalFileSystem.PartialSuffix);
        Damage(partial);

        var (again, _) = await PairAsync(pc, phone);
        var denied = await Assert.ThrowsAsync<RequestDeniedException>(() => pc.ResumeAsync(again, pending, NoConflicts,
            null, TestContext.Current.CancellationToken));

        Assert.Equal(DenialReason.Corrupted, denied.Reason);
        Assert.Empty(Directory.GetFileSystemEntries(inbox));
        Assert.Empty(pc.Journal.PendingWith("phone"));
    }

    /// <summary>Changes one byte in the middle, as a faulty disk might; size and date stay.</summary>
    private static void Damage(string path)
    {
        var modified = File.GetLastWriteTimeUtc(path);
        using (var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite))
        {
            file.Seek(file.Length / 2, SeekOrigin.Begin);
            var value = file.ReadByte();
            file.Seek(-1, SeekOrigin.Current);
            file.WriteByte((byte)(value ^ 0xFF));
        }

        File.SetLastWriteTimeUtc(path, modified);
    }

    [Fact]
    public async Task A_refused_continuation_stays_pending()
    {
        var (pc, phone, _) = await BreakOffAPullAsync();
        await using var _1 = pc;
        await using var _2 = phone;
        var pending = Assert.Single(pc.Journal.PendingWith("phone"));
        phone.Settings.ConfirmEach = true;
        phone.ApprovalRequested += (_, request) => request.Reject();

        var (session, _) = await PairAsync(pc, phone);
        var denied = await Assert.ThrowsAsync<RequestDeniedException>(() => pc.ResumeAsync(session, pending, NoConflicts,
            null, TestContext.Current.CancellationToken));

        Assert.Equal(DenialReason.RejectedByUser, denied.Reason);
        Assert.Equal(pending.Id, Assert.Single(pc.Journal.PendingWith("phone")).Id);
        Assert.True(File.Exists(pending.Partial!.PartialPath));
    }

    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
