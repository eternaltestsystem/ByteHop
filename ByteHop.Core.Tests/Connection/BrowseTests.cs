using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using ByteHop.Core.Devices;
using ByteHop.Core.Sessions;
using ByteHop.Core.Settings;
using Xunit;

namespace ByteHop.Core.Tests.Connection;

/// <summary>Two devices in one process, paired over loopback, browsing each other's shares.</summary>
public sealed class BrowseTests : IDisposable
{
    private readonly TestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private DesktopDevice NewDevice(string id, string name, params string[] sharedFolders)
    {
        var settings = new DeviceSettings
        {
            DeviceId = id,
            GeneratedName = name,
            SharedFolders = sharedFolders.ToList(),
        };
        var device = TestDevices.CreateDesktop(_folder.Combine("data-" + id), settings: settings);
        device.Connections.Start(0);
        return device;
    }

    /// <summary>Pairs <paramref name="from"/> with <paramref name="to"/> and returns both sessions.</summary>
    private static async Task<(Session Initiator, Session Responder)> PairAsync(Device from, Device to, ViewMode mode)
    {
        var request = new TaskCompletionSource<IncomingRequest>();
        var responder = new TaskCompletionSource<Session>();
        to.Connections.RequestReceived += (_, r) => { r.Accept(); request.TrySetResult(r); };
        to.Connections.SessionStarted += (_, s) => responder.TrySetResult(s);

        var outgoing = await from.ConnectAsync(
            new Peer(to.Settings.DeviceId, to.Name, "", IPAddress.Loopback, to.Connections.Port), mode,
            TestContext.Current.CancellationToken);
        var code = (await request.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)).Code;
        var result = await outgoing.SubmitCodeAsync(code, TestContext.Current.CancellationToken);
        Assert.Equal(CodeResultKind.Accepted, result.Kind);
        return (result.Session!, await responder.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Both_sides_see_each_others_shares_and_folders_when_mutual()
    {
        var photos = _folder.Combine("phone", "Bilder");
        _folder.CreateFile(Path.Combine("phone", "Bilder", "Urlaub", "IMG_2041.jpg"), "12345");
        _folder.CreateFile(Path.Combine("phone", "Bilder", "Notizen.txt"), "abc");
        var docs = _folder.Combine("pc", "Dokumente");
        _folder.CreateFile(Path.Combine("pc", "Dokumente", "Angebot.pdf"));
        await using var pc = NewDevice("pc", "BlueFoxRiver", docs);
        await using var phone = NewDevice("phone", "RedOwlLake", photos);

        var (fromPc, fromPhone) = await PairAsync(pc, phone, ViewMode.Mutual);

        var share = Assert.Single(await fromPc.GetSharesAsync(TestContext.Current.CancellationToken));
        Assert.Equal("Bilder", share.Name);
        var top = await fromPc.ListAsync(share.Id, "", TestContext.Current.CancellationToken);
        Assert.Equal(["Urlaub", "Notizen.txt"], top.Select(e => e.Name));
        Assert.True(top[0].IsDirectory);
        Assert.Equal(3, top[1].Size);
        var inner = Assert.Single(await fromPc.ListAsync(share.Id, "Urlaub", TestContext.Current.CancellationToken));
        Assert.Equal(("IMG_2041.jpg", 5L), (inner.Name, inner.Size));

        var back = Assert.Single(await fromPhone.GetSharesAsync(TestContext.Current.CancellationToken));
        Assert.Equal("Dokumente", back.Name);
    }

    [Fact]
    public async Task Only_me_hides_the_asking_devices_shares()
    {
        var docs = _folder.Combine("pc", "Dokumente");
        Directory.CreateDirectory(docs);
        var photos = _folder.Combine("phone", "Bilder");
        Directory.CreateDirectory(photos);
        await using var pc = NewDevice("pc", "BlueFoxRiver", docs);
        await using var phone = NewDevice("phone", "RedOwlLake", photos);

        var (fromPc, fromPhone) = await PairAsync(pc, phone, ViewMode.OnlyMe);

        Assert.Single(await fromPc.GetSharesAsync(TestContext.Current.CancellationToken));
        var denied = await Assert.ThrowsAsync<RequestDeniedException>(() =>
            fromPhone.GetSharesAsync(TestContext.Current.CancellationToken));
        Assert.Equal(DenialReason.SharesHidden, denied.Reason);
    }

    [Fact]
    public async Task Paths_cannot_leave_the_share_and_unknown_shares_are_not_found()
    {
        var photos = _folder.Combine("phone", "Bilder");
        _folder.CreateFile(Path.Combine("phone", "geheim.txt"));
        Directory.CreateDirectory(photos);
        await using var pc = NewDevice("pc", "BlueFoxRiver");
        await using var phone = NewDevice("phone", "RedOwlLake", photos);
        var (fromPc, _) = await PairAsync(pc, phone, ViewMode.OnlyMe);
        var share = Assert.Single(await fromPc.GetSharesAsync(TestContext.Current.CancellationToken));

        var escape = await Assert.ThrowsAsync<RequestDeniedException>(() =>
            fromPc.ListAsync(share.Id, "../", TestContext.Current.CancellationToken));
        var unknown = await Assert.ThrowsAsync<RequestDeniedException>(() =>
            fromPc.ListAsync("nope", "", TestContext.Current.CancellationToken));
        var missing = await Assert.ThrowsAsync<RequestDeniedException>(() =>
            fromPc.ListAsync(share.Id, "gibt-es-nicht", TestContext.Current.CancellationToken));

        Assert.Equal(DenialReason.OutsideShare, escape.Reason);
        Assert.Equal(DenialReason.NotFound, unknown.Reason);
        Assert.Equal(DenialReason.NotFound, missing.Reason);
    }

    [Fact]
    public void A_folder_inside_a_shared_folder_and_missing_folders_are_not_offered_separately()
    {
        var top = _folder.Combine("Bilder");
        var inner = _folder.Combine("Bilder", "Urlaub");
        Directory.CreateDirectory(inner);
        var device = TestDevices.CreateDesktop(_folder.Combine("data"), settings: new DeviceSettings
        {
            DeviceId = "x",
            GeneratedName = "BlueFoxRiver",
            SharedFolders = [inner, top, _folder.Combine("weg")],
        });

        var share = Assert.Single(device.GetShares());

        Assert.Equal("Bilder", share.Name);
        Assert.Equal(share.Id, Assert.Single(device.GetShares()).Id); // stable
    }

    [Fact]
    public async Task A_request_after_the_session_ended_fails_clearly()
    {
        var photos = _folder.Combine("phone", "Bilder");
        Directory.CreateDirectory(photos);
        await using var pc = NewDevice("pc", "BlueFoxRiver");
        await using var phone = NewDevice("phone", "RedOwlLake", photos);
        var (fromPc, _) = await PairAsync(pc, phone, ViewMode.OnlyMe);

        await fromPc.DisconnectAsync();

        await Assert.ThrowsAsync<IOException>(() => fromPc.GetSharesAsync(TestContext.Current.CancellationToken));
    }
}
