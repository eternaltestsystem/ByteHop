using System;
using System.Net;
using System.Threading.Tasks;
using ByteHop.Core.Connection;
using ByteHop.Core.Sessions;
using ByteHop.Core.Settings;
using Xunit;

namespace ByteHop.Core.Tests.Connection;

/// <summary>
/// Each device proves its fixed key while pairing; a device that copies the id and name of a known
/// device but lacks its key is noticed.
/// </summary>
public sealed class DeviceKeyTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private static ConnectionManager NewManager(string id, string name, byte[]? deviceKey)
    {
        var manager = new ConnectionManager(() => new LocalIdentity(id, name, "machine-" + id, "Linux", deviceKey));
        manager.Start(0);
        return manager;
    }

    private static async Task<(OutgoingConnection Outgoing, IncomingRequest Request, Session Initiator, Session Responder)>
        PairAsync(ConnectionManager from, ConnectionManager to, string toId)
    {
        var request = new TaskCompletionSource<IncomingRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new TaskCompletionSource<Session>(TaskCreationOptions.RunContinuationsAsynchronously);
        to.RequestReceived += (_, r) => { r.Accept(); request.TrySetResult(r); };
        to.SessionStarted += (_, s) => session.TrySetResult(s);
        var outgoing = await from.ConnectAsync(new Peer(toId, "x", "", IPAddress.Loopback, to.Port), ViewMode.OnlyMe,
            TestContext.Current.CancellationToken);
        var shown = await request.Task.WaitAsync(Wait, TestContext.Current.CancellationToken);
        var result = await outgoing.SubmitCodeAsync(shown.Code, TestContext.Current.CancellationToken);
        Assert.Equal(CodeResultKind.Accepted, result.Kind);
        return (outgoing, shown, result.Session!, await session.Task.WaitAsync(Wait, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Both_sides_learn_the_proven_key_of_the_other_before_the_code_is_entered()
    {
        var pcKey = DeviceKey.Create();
        var phoneKey = DeviceKey.Create();
        await using var pc = NewManager("pc", "BlueFoxRiver", pcKey);
        await using var phone = NewManager("phone", "RedOwlLake", phoneKey);

        var (outgoing, request, initiator, responder) = await PairAsync(pc, phone, "phone");

        Assert.Equal(DeviceKey.PublicKeyOf(phoneKey), outgoing.PeerDeviceKey);
        Assert.Equal(DeviceKey.PublicKeyOf(pcKey), request.PeerDeviceKey);
        Assert.Equal(DeviceKey.PublicKeyOf(phoneKey), initiator.PeerDeviceKey);
        Assert.Equal(DeviceKey.PublicKeyOf(pcKey), responder.PeerDeviceKey);
    }

    [Fact]
    public async Task A_copied_id_without_the_key_is_noticed_at_the_next_connection()
    {
        var settings = new DeviceSettings();
        await using var pc = NewManager("pc", "BlueFoxRiver", DeviceKey.Create());
        await using (var papa = NewManager("papa", "Papa", DeviceKey.Create()))
        {
            var first = await PairAsync(pc, papa, "papa");
            Assert.Equal(DeviceKeyStatus.Unknown, DeviceKeyPins.Check(settings, "papa", first.Outgoing.PeerDeviceKey));
            Assert.True(DeviceKeyPins.PinIfNew(settings, "papa", first.Initiator.PeerDeviceKey));
            Assert.Equal(DeviceKeyStatus.Known, DeviceKeyPins.Check(settings, "papa", first.Outgoing.PeerDeviceKey));
            await first.Initiator.DisconnectAsync();
        }

        await using var impostor = NewManager("papa", "Papa", DeviceKey.Create());
        var second = await PairAsync(pc, impostor, "papa");

        Assert.Equal(DeviceKeyStatus.Changed, DeviceKeyPins.Check(settings, "papa", second.Outgoing.PeerDeviceKey));
    }

    [Fact]
    public async Task A_device_without_a_key_proves_nothing_and_counts_as_changed_once_a_key_was_seen()
    {
        var settings = new DeviceSettings();
        DeviceKeyPins.PinIfNew(settings, "papa", DeviceKey.PublicKeyOf(DeviceKey.Create()));
        await using var pc = NewManager("pc", "BlueFoxRiver", DeviceKey.Create());
        await using var keyless = NewManager("papa", "Papa", null);

        var (outgoing, request, _, _) = await PairAsync(pc, keyless, "papa");

        Assert.Null(outgoing.PeerDeviceKey);
        Assert.NotNull(request.PeerDeviceKey);
        Assert.Equal(DeviceKeyStatus.Changed, DeviceKeyPins.Check(settings, "papa", outgoing.PeerDeviceKey));
    }

    [Fact]
    public void A_signature_fits_only_its_role_and_its_data()
    {
        var key = DeviceKey.Create();
        var publicKey = DeviceKey.PublicKeyOf(key);
        var signature = DeviceKey.Sign(key, "responder", [1, 2, 3]);

        Assert.True(DeviceKey.Verify(publicKey, "responder", [1, 2, 3], signature));
        Assert.False(DeviceKey.Verify(publicKey, "initiator", [1, 2, 3], signature));
        Assert.False(DeviceKey.Verify(publicKey, "responder", [1, 2, 4], signature));
        Assert.False(DeviceKey.Verify(DeviceKey.PublicKeyOf(DeviceKey.Create()), "responder", [1, 2, 3], signature));
        Assert.False(DeviceKey.Verify([9, 9, 9], "responder", [1, 2, 3], signature));
    }

    [Fact]
    public void Accepting_replaces_the_remembered_key()
    {
        var settings = new DeviceSettings();
        var old = DeviceKey.PublicKeyOf(DeviceKey.Create());
        var replacement = DeviceKey.PublicKeyOf(DeviceKey.Create());
        DeviceKeyPins.PinIfNew(settings, "papa", old);

        Assert.False(DeviceKeyPins.PinIfNew(settings, "papa", replacement)); // the first key stays
        DeviceKeyPins.Accept(settings, "papa", replacement);

        Assert.Equal(DeviceKeyStatus.Known, DeviceKeyPins.Check(settings, "papa", replacement));
        Assert.Equal(DeviceKeyStatus.Changed, DeviceKeyPins.Check(settings, "papa", old));
    }

    [Fact]
    public void Every_device_gets_its_key_once_and_keeps_it()
    {
        using var folder = new TestFolder();
        var path = folder.Combine("settings.json");

        var first = new SettingsStore(path).LoadOrCreate();
        var second = new SettingsStore(path).LoadOrCreate();

        Assert.NotNull(first.DeviceKey);
        Assert.Equal(first.DeviceKey, second.DeviceKey);
    }
}
