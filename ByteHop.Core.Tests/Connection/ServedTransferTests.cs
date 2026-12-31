using System;
using System.Collections.Concurrent;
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
/// The device that receives a request shows the transfer as well: how far it is, that every file arrived,
/// and it can stop it.
/// </summary>
public sealed class ServedTransferTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(15);
    private readonly TestFolder _folder = new();
    private readonly ConcurrentQueue<ServedTransfer> _reports = new();

    public void Dispose() => _folder.Dispose();

    private static ConflictResolver Answer(ConflictAction action) => _ =>
        Task.FromResult<ConflictDecision?>(new ConflictDecision(action, true));

    private static void CreateFile(string path, long size)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream = File.Create(path);
        var data = new byte[size];
        Random.Shared.NextBytes(data);
        stream.Write(data);
    }

    /// <summary>The phone shares a folder; the PC fetches from it or uploads to it.</summary>
    private async Task<(Session Session, DesktopDevice Owner, RemoteShare Share, DesktopDevice Pc, SlowLink? Link)> ConnectAsync(
        double? bytesPerSecond = null, bool confirmEach = false)
    {
        Directory.CreateDirectory(_folder.Combine("share"));
        Directory.CreateDirectory(_folder.Combine("pc"));
        var owner = TestDevices.CreateDesktop(_folder.Combine("data-phone"), settings: new DeviceSettings
        {
            DeviceId = "phone", GeneratedName = "RedOwlLake", SharedFolders = [_folder.Combine("share")],
            AllowPush = true, ConfirmEach = confirmEach,
        });
        owner.Connections.Start(0);
        owner.ServedTransferChanged += (_, report) => _reports.Enqueue(report);
        var pc = TestDevices.CreateDesktop(_folder.Combine("data-pc"),
            settings: new DeviceSettings { DeviceId = "pc", GeneratedName = "BlueFoxRiver" });
        pc.Connections.Start(0);
        var link = bytesPerSecond is { } rate ? SlowLink.Start(owner.Connections.Port, rate) : null;
        var request = new TaskCompletionSource<IncomingRequest>();
        owner.Connections.RequestReceived += (_, r) => { r.Accept(); request.TrySetResult(r); };
        var outgoing = await pc.ConnectAsync(
            new Peer("phone", "RedOwlLake", "", IPAddress.Loopback, link?.Port ?? owner.Connections.Port), ViewMode.OnlyMe,
            TestContext.Current.CancellationToken);
        var code = (await request.Task.WaitAsync(Wait, TestContext.Current.CancellationToken)).Code;
        var session = (await outgoing.SubmitCodeAsync(code, TestContext.Current.CancellationToken)).Session!;
        var share = Assert.Single(await session.GetSharesAsync(TestContext.Current.CancellationToken));
        return (session, owner, share, pc, link);
    }

    /// <summary>Reports come on other threads; the last one may follow the answer that ends the transfer.</summary>
    private async Task<ServedTransfer> LastReportAsync()
    {
        for (var i = 0; i < 50 && (_reports.IsEmpty || _reports.Last().State == ServedTransferState.Running); i++)
        {
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        return _reports.Last();
    }

    [Fact]
    public async Task A_fetch_from_here_is_shown_while_it_runs_and_reported_once_when_every_file_arrived()
    {
        CreateFile(_folder.Combine("share", "a.bin"), Device.FastChunkSize * 3 + 100);
        CreateFile(_folder.Combine("share", "b.bin"), 10);
        var (session, owner, share, pc, _) = await ConnectAsync();
        await using var _o = owner;
        await using var _p = pc;

        await pc.PullAsync(session, share.Id, "", ["a.bin", "b.bin"], new FileRef(_folder.Combine("pc")),
            Answer(ConflictAction.Overwrite), null, TestContext.Current.CancellationToken);

        var last = await LastReportAsync();
        var reports = _reports.ToList();
        Assert.Equal(ServedTransferState.Completed, last.State);
        Assert.Equal(1, reports.Count(r => r.State != ServedTransferState.Running));
        Assert.False(last.Receiving);
        Assert.Equal("BlueFoxRiver", last.PeerName);
        Assert.Equal(2, last.FilesDone);
        Assert.Equal(2, last.FileCount);
        Assert.Equal(Device.FastChunkSize * 3 + 110L, last.Moved);
        var first = reports.Where(r => r.FileName == "a.bin" && r.State == ServedTransferState.Running).Select(r => r.FileDone).ToList();
        Assert.Equal(first.OrderBy(d => d), first);
        Assert.Equal(Device.FastChunkSize * 3 + 100L, first[^1]);
        Assert.Equal(2, reports.First(r => r.FileName == "b.bin").FileNumber);
    }

    [Fact]
    public async Task An_upload_here_is_reported_when_every_file_arrived()
    {
        CreateFile(_folder.Combine("pc", "film.mp4"), Device.FastChunkSize + 1);
        var (session, owner, share, pc, _) = await ConnectAsync();
        await using var _o = owner;
        await using var _p = pc;

        await pc.PushAsync(session, new FileRef(_folder.Combine("pc")), ["film.mp4"], share.Id, "",
            Answer(ConflictAction.Overwrite), null, TestContext.Current.CancellationToken);

        var last = await LastReportAsync();
        Assert.Equal(ServedTransferState.Completed, last.State);
        Assert.True(last.Receiving);
        Assert.Equal("film.mp4", last.FileName);
        Assert.Equal(1, last.FilesDone);
    }

    [Fact]
    public async Task Files_the_other_device_skips_do_not_count()
    {
        CreateFile(_folder.Combine("share", "a.bin"), 100);
        CreateFile(_folder.Combine("share", "b.bin"), 100);
        CreateFile(_folder.Combine("pc", "b.bin"), 5);
        var (session, owner, share, pc, _) = await ConnectAsync();
        await using var _o = owner;
        await using var _p = pc;

        await pc.PullAsync(session, share.Id, "", ["a.bin", "b.bin"], new FileRef(_folder.Combine("pc")),
            Answer(ConflictAction.Skip), null, TestContext.Current.CancellationToken);

        var last = await LastReportAsync();
        Assert.Equal(ServedTransferState.Completed, last.State);
        Assert.Equal(1, last.FilesDone);
    }

    [Fact]
    public async Task Cancelling_over_there_ends_it_here_without_completing()
    {
        CreateFile(_folder.Combine("share", "big.bin"), 32L * 1024 * 1024);
        var (session, owner, share, pc, link) = await ConnectAsync(bytesPerSecond: 10 * 1024 * 1024);
        using var _l = link;
        await using var _o = owner;
        await using var _p = pc;
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(1));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pc.PullAsync(session, share.Id, "", ["big.bin"],
            new FileRef(_folder.Combine("pc")), Answer(ConflictAction.Overwrite), null, cancel.Token));

        var last = await LastReportAsync();
        Assert.Equal(ServedTransferState.Ended, last.State);
        Assert.DoesNotContain(_reports, r => r.State == ServedTransferState.Completed);
    }

    [Fact]
    public async Task Stopping_an_upload_here_tells_the_other_device_and_keeps_nothing_half()
    {
        CreateFile(_folder.Combine("pc", "big.bin"), 32L * 1024 * 1024);
        var (session, owner, share, pc, link) = await ConnectAsync(bytesPerSecond: 10 * 1024 * 1024);
        using var _l = link;
        await using var _o = owner;
        await using var _p = pc;
        var running = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        owner.ServedTransferChanged += (_, report) =>
        {
            if (report.FileDone > 0)
            {
                running.TrySetResult(report.Id);
            }
        };

        var upload = pc.PushAsync(session, new FileRef(_folder.Combine("pc")), ["big.bin"], share.Id, "",
            Answer(ConflictAction.Overwrite), null, TestContext.Current.CancellationToken);
        await owner.CancelServedTransferAsync(await running.Task.WaitAsync(Wait, TestContext.Current.CancellationToken));

        var stopped = await Assert.ThrowsAsync<RequestDeniedException>(() => upload.WaitAsync(Wait, TestContext.Current.CancellationToken));
        Assert.Equal(DenialReason.CancelledByOther, stopped.Reason);
        Assert.Equal(ServedTransferState.Ended, (await LastReportAsync()).State);
        Assert.Empty(Directory.GetFiles(_folder.Combine("share")));
        Assert.True(session.IsActive);
    }

    [Fact]
    public async Task A_refused_upload_is_never_shown()
    {
        CreateFile(_folder.Combine("pc", "a.txt"), 10);
        var (session, owner, share, pc, _) = await ConnectAsync(confirmEach: true);
        await using var _o = owner;
        await using var _p = pc;
        owner.ApprovalRequested += (_, request) => request.Reject();

        await Assert.ThrowsAsync<RequestDeniedException>(() => pc.PushAsync(session, new FileRef(_folder.Combine("pc")),
            ["a.txt"], share.Id, "", Answer(ConflictAction.Overwrite), null, TestContext.Current.CancellationToken));

        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Empty(_reports);
    }
}
