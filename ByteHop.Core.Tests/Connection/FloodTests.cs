using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using ByteHop.Core.Connection;
using ByteHop.Core.Devices;
using ByteHop.Core.Files;
using ByteHop.Core.Sessions;
using ByteHop.Core.Settings;
using Xunit;

namespace ByteHop.Core.Tests.Connection;

/// <summary>
/// Anyone in the network can connect, and a paired device can send any request. Neither may make this
/// device reserve memory or threads without limit.
/// </summary>
public sealed class FloodTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(15);
    private readonly TestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private static byte[] Header(int length)
    {
        var header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, length);
        return header;
    }

    [Fact]
    public async Task Before_pairing_a_large_frame_is_refused_without_reserving_it()
    {
        var frames = new FrameStream(new MemoryStream(Header(FrameStream.MaxFrameLength)));

        await Assert.ThrowsAsync<InvalidDataException>(() => frames.ReadAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Once_paired_a_large_piece_fits()
    {
        var wire = new MemoryStream();
        var key1 = new byte[32];
        var key2 = new byte[32];
        key2[0] = 1;
        var sender = new SecureChannel(new FrameStream(wire), key1, key2);
        var piece = new byte[Device.FastChunkSize + 1024];
        await sender.SendAsync(piece, TestContext.Current.CancellationToken);
        wire.Position = 0;
        var receiver = new SecureChannel(new FrameStream(wire), key2, key1);

        var received = await receiver.ReceiveAsync(TestContext.Current.CancellationToken);

        Assert.Equal(piece.Length, received!.Length);
    }

    [Fact]
    public async Task Connections_that_never_pair_cannot_pile_up()
    {
        await using var manager = new ConnectionManager(() => new LocalIdentity("pc", "BlueFoxRiver", "machine", "Linux"));
        manager.Start(0);
        var idle = Enumerable.Range(0, ConnectionManager.MaxOpenHandshakes).Select(_ => new TcpClient()).ToList();
        try
        {
            foreach (var client in idle)
            {
                await client.ConnectAsync(IPAddress.Loopback, manager.Port, TestContext.Current.CancellationToken);
            }

            await Task.Delay(300, TestContext.Current.CancellationToken);
            using var extra = new TcpClient();
            await extra.ConnectAsync(IPAddress.Loopback, manager.Port, TestContext.Current.CancellationToken);

            // Closed at once instead of waiting for the handshake timeout.
            var read = await extra.GetStream().ReadAsync(new byte[1], TestContext.Current.CancellationToken)
                .AsTask().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.Equal(0, read);
        }
        finally
        {
            idle.ForEach(client => client.Dispose());
        }
    }

    [Fact]
    public async Task A_device_cannot_open_transfers_without_end()
    {
        _folder.CreateFile("share/a.txt");
        await using var owner = TestDevices.CreateDesktop(_folder.Combine("data-phone"), settings: new DeviceSettings
        {
            DeviceId = "phone", GeneratedName = "RedOwlLake", SharedFolders = [_folder.Combine("share")], ConfirmEach = false,
        });
        owner.Connections.Start(0);
        await using var pc = TestDevices.CreateDesktop(_folder.Combine("data-pc"),
            settings: new DeviceSettings { DeviceId = "pc", GeneratedName = "BlueFoxRiver" });
        pc.Connections.Start(0);
        var request = new TaskCompletionSource<IncomingRequest>();
        owner.Connections.RequestReceived += (_, r) => { r.Accept(); request.TrySetResult(r); };
        await using var outgoing = await pc.ConnectAsync(
            new Peer("phone", "RedOwlLake", "", IPAddress.Loopback, owner.Connections.Port), ViewMode.OnlyMe,
            TestContext.Current.CancellationToken);
        var code = (await request.Task.WaitAsync(Wait, TestContext.Current.CancellationToken)).Code;
        var session = (await outgoing.SubmitCodeAsync(code, TestContext.Current.CancellationToken)).Session!;
        var share = Assert.Single(await session.GetSharesAsync(TestContext.Current.CancellationToken));

        for (var i = 0; i < Device.MaxOpenTransfers; i++)
        {
            await session.StartPullAsync(share.Id, "", ["a.txt"], TestContext.Current.CancellationToken);
        }

        var denied = await Assert.ThrowsAsync<RequestDeniedException>(() =>
            session.StartPullAsync(share.Id, "", ["a.txt"], TestContext.Current.CancellationToken));
        Assert.Equal(DenialReason.Busy, denied.Reason);
    }

    [Fact]
    public async Task A_malformed_request_is_answered_at_once_instead_of_leaving_the_other_device_waiting()
    {
        _folder.CreateFile("share/a.txt");
        await using var owner = TestDevices.CreateDesktop(_folder.Combine("data-phone"), settings: new DeviceSettings
        {
            DeviceId = "phone", GeneratedName = "RedOwlLake", SharedFolders = [_folder.Combine("share")],
            AllowPush = true, ConfirmEach = false,
        });
        owner.Connections.Start(0);
        await using var pc = TestDevices.CreateDesktop(_folder.Combine("data-pc"),
            settings: new DeviceSettings { DeviceId = "pc", GeneratedName = "BlueFoxRiver" });
        pc.Connections.Start(0);
        var request = new TaskCompletionSource<IncomingRequest>();
        owner.Connections.RequestReceived += (_, r) => { r.Accept(); request.TrySetResult(r); };
        await using var outgoing = await pc.ConnectAsync(
            new Peer("phone", "RedOwlLake", "", IPAddress.Loopback, owner.Connections.Port), ViewMode.OnlyMe,
            TestContext.Current.CancellationToken);
        var code = (await request.Task.WaitAsync(Wait, TestContext.Current.CancellationToken)).Code;
        var session = (await outgoing.SubmitCodeAsync(code, TestContext.Current.CancellationToken)).Session!;
        var share = Assert.Single(await session.GetSharesAsync(TestContext.Current.CancellationToken));
        var started = System.Diagnostics.Stopwatch.StartNew();

        // A fetch of a file without any name: nothing the app itself would send.
        await Assert.ThrowsAsync<RequestDeniedException>(() =>
            session.StartPullAsync(share.Id, "", [null!], TestContext.Current.CancellationToken));

        Assert.True(started.Elapsed < TimeSpan.FromSeconds(5), $"answered after {started.Elapsed}");
        Assert.True(session.IsActive);
    }
}
