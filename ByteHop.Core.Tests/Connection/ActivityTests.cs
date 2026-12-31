using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using ByteHop.Core.Activity;
using ByteHop.Core.Devices;
using ByteHop.Core.Files;
using ByteHop.Core.Sessions;
using ByteHop.Core.Settings;
using Xunit;

namespace ByteHop.Core.Tests.Connection;

/// <summary>Both devices write what happened into their own activity log.</summary>
public sealed class ActivityTests : IDisposable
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

    private static Peer PeerOf(Device device) =>
        new(device.Settings.DeviceId, device.Name, "machine-" + device.Settings.DeviceId, IPAddress.Loopback,
            device.Connections.Port, "Linux");

    private static async Task<(Session Pc, Session Phone)> PairAsync(Device from, Device to)
    {
        var request = new TaskCompletionSource<IncomingRequest>();
        var responder = new TaskCompletionSource<Session>();
        to.Connections.RequestReceived += (_, r) => { r.Accept(); request.TrySetResult(r); };
        to.Connections.SessionStarted += (_, s) => responder.TrySetResult(s);
        var outgoing = await from.ConnectAsync(PeerOf(to), ViewMode.Mutual, TestContext.Current.CancellationToken);
        var code = (await request.Task.WaitAsync(Wait, TestContext.Current.CancellationToken)).Code;
        var result = await outgoing.SubmitCodeAsync(code, TestContext.Current.CancellationToken);
        return (result.Session!, await responder.Task.WaitAsync(Wait, TestContext.Current.CancellationToken));
    }

    private static ActivityEntry[] Entries(Device device, ActivityAction action) =>
        device.Log.Query(new ActivityFilter { Actions = [action] }).Items.ToArray();

    [Fact]
    public async Task A_session_with_a_fetch_and_a_refusal_appears_on_both_sides()
    {
        _folder.CreateFile(Path.Combine("phone", "Bilder", "a.jpg"), "aaa");
        _folder.CreateFile(Path.Combine("phone", "Bilder", "b.jpg"), "bb");
        var target = _folder.Combine("pc", "Ziel");
        Directory.CreateDirectory(target);
        await using var pc = NewDevice("pc", "BlueFoxRiver");
        await using var phone = NewDevice("phone", "RedOwlLake", null, _folder.Combine("phone", "Bilder"));
        var answers = new Queue<bool>([true, false]);
        phone.ApprovalRequested += (_, request) => { if (answers.Dequeue()) request.Approve(); else request.Reject(); };
        var (session, phoneSession) = await PairAsync(pc, phone);
        var share = Assert.Single(await session.GetSharesAsync(TestContext.Current.CancellationToken));
        ConflictResolver skip = _ => Task.FromResult<ConflictDecision?>(null);

        await pc.PullAsync(session, share.Id, "", ["a.jpg"], new FileRef(target), skip, null, TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<RequestDeniedException>(() => pc.PullAsync(session, share.Id, "", ["b.jpg"],
            new FileRef(target), skip, null, TestContext.Current.CancellationToken));
        var ended = new TaskCompletionSource();
        phoneSession.Ended += (_, _) => ended.TrySetResult();
        await session.DisconnectAsync();
        await ended.Task.WaitAsync(Wait, TestContext.Current.CancellationToken);

        var pcPulls = Entries(pc, ActivityAction.Pull);
        var phonePulls = Entries(phone, ActivityAction.Pull);
        Assert.Equal([("b.jpg", ActivityResult.Rejected), ("a.jpg", ActivityResult.Success)],
            pcPulls.Select(e => (e.Name, e.Result)));
        Assert.All(pcPulls, e => Assert.Equal(ActivityDirection.Outgoing, e.Direction));
        Assert.Equal([("b.jpg", ActivityResult.Rejected), ("a.jpg", ActivityResult.Success)],
            phonePulls.Select(e => (e.Name, e.Result)));
        Assert.All(phonePulls, e => Assert.Equal(ActivityDirection.Incoming, e.Direction));
        Assert.Equal(3L, phonePulls[1].Size);

        var pcSession = Assert.Single(pc.Log.Sessions());
        Assert.Equal(("RedOwlLake", 2, true), (pcSession.Session.PeerName, pcSession.ActionCount, pcSession.Session.Connected));
        Assert.Equal("Local", pcSession.Session.EndReason);
        Assert.Equal("Remote", Assert.Single(phone.Log.Sessions()).Session.EndReason);
        Assert.Single(Entries(pc, ActivityAction.Connect));
        Assert.Single(Entries(phone, ActivityAction.Disconnect));
    }

    [Fact]
    public async Task Three_wrong_codes_leave_an_attempt_on_both_sides()
    {
        await using var pc = NewDevice("pc", "BlueFoxRiver");
        await using var phone = NewDevice("phone", "RedOwlLake");
        var request = new TaskCompletionSource<IncomingRequest>();
        phone.Connections.RequestReceived += (_, r) => { r.Accept(); request.TrySetResult(r); };
        var outgoing = await pc.ConnectAsync(PeerOf(phone), ViewMode.OnlyMe, TestContext.Current.CancellationToken);
        var shown = await request.Task.WaitAsync(Wait, TestContext.Current.CancellationToken);
        var finished = new TaskCompletionSource();
        shown.Finished += (_, _) => finished.TrySetResult();
        var wrong = shown.Code == "000000" ? "111111" : "000000";

        for (var i = 0; i < 3; i++)
        {
            await outgoing.SubmitCodeAsync(wrong, TestContext.Current.CancellationToken);
        }

        await finished.Task.WaitAsync(Wait, TestContext.Current.CancellationToken);
        await Task.Delay(100, TestContext.Current.CancellationToken);

        foreach (var device in new Device[] { pc, phone })
        {
            var attempt = Assert.Single(device.Log.Sessions());
            Assert.False(attempt.Session.Connected);
            Assert.Equal(3, Entries(device, ActivityAction.WrongCode).Length);
            var connect = Assert.Single(Entries(device, ActivityAction.Connect));
            Assert.Equal((ActivityResult.Rejected, nameof(DenialReason.Locked)), (connect.Result, connect.Detail));
        }
    }

    [Fact]
    public async Task Deleting_is_logged_and_the_trash_knows_who_deleted()
    {
        _folder.CreateFile(Path.Combine("phone", "Download", "weg.txt"), "12345");
        await using var pc = NewDevice("pc", "BlueFoxRiver");
        await using var phone = NewDevice("phone", "RedOwlLake", s => { s.AllowDelete = true; s.ConfirmEach = false; },
            _folder.Combine("phone", "Download"));
        phone.ApprovalRequested += (_, request) => request.Approve();
        var (session, _) = await PairAsync(pc, phone);
        var share = Assert.Single(await session.GetSharesAsync(TestContext.Current.CancellationToken));

        await pc.RequestRemoteDeleteModeAsync(session, TestContext.Current.CancellationToken);
        await pc.DeleteRemoteAsync(session, share.Id, "", ["weg.txt"], TestContext.Current.CancellationToken);
        await pc.EndRemoteDeleteModeAsync(session, TestContext.Current.CancellationToken);
        await Task.Delay(200, TestContext.Current.CancellationToken);

        Assert.Equal(("weg.txt", ActivityResult.Success), (Entries(pc, ActivityAction.Delete).Single().Name, Entries(pc, ActivityAction.Delete).Single().Result));
        Assert.Equal(ActivityDirection.Incoming, Entries(phone, ActivityAction.Delete).Single().Direction);
        Assert.Equal(["off", "on:5"], Entries(pc, ActivityAction.DeleteMode).Select(e => e.Detail));
        Assert.Equal(["off", "on:5"], Entries(phone, ActivityAction.DeleteMode).Select(e => e.Detail));

        var trashed = Assert.Single(phone.Trash.List());
        Assert.Equal(("weg.txt", $"BlueFoxRiver ({Environment.MachineName})", 5L), (trashed.Name, trashed.DeletedBy, trashed.Size));
    }
}
