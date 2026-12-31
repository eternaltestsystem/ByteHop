using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using ByteHop.Core.Connection;
using ByteHop.Core.Devices;
using ByteHop.Core.Files;
using ByteHop.Core.Sessions;
using ByteHop.Core.Settings;
using Xunit;

namespace ByteHop.Core.Tests.Connection;

/// <summary>
/// Cancelling a transfer on a slow network (WLAN): it stops at once, and the connection stays usable.
/// A piece of 4 MB takes a while to send there, so cancelling often comes in the middle of one.
/// </summary>
public sealed class CancelTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(15);
    private readonly TestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private static ConflictResolver Overwrite => _ =>
        Task.FromResult<ConflictDecision?>(new ConflictDecision(ConflictAction.Overwrite, true));

    [Fact]
    public async Task A_frame_cancelled_while_it_is_written_still_arrives_whole()
    {
        var wire = new MemoryStream();
        var frames = new FrameStream(new SlowStream(wire));
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));
        var clock = Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            frames.WriteAsync(new byte[2 * 1024 * 1024], cancel.Token));
        var returned = clock.Elapsed;
        await frames.WriteAsync(new byte[] { 7 }, TestContext.Current.CancellationToken);

        // The caller is free at once, and the next frame follows the whole first one.
        Assert.True(returned < TimeSpan.FromMilliseconds(200), $"returned after {returned.TotalMilliseconds:0} ms");
        var bytes = wire.ToArray();
        Assert.Equal(4 + 2 * 1024 * 1024 + 4 + 1, bytes.Length);
        Assert.Equal(2 * 1024 * 1024, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(0, 4)));
        Assert.Equal(1, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(4 + 2 * 1024 * 1024, 4)));
    }

    [Fact]
    public async Task Disconnecting_does_not_wait_for_a_device_that_stopped_reading()
    {
        var frames = new FrameStream(new StuckStream());
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            frames.WriteAsync(new byte[16], cancel.Token).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        await frames.DisposeAsync();
    }

    [Fact]
    public async Task A_send_waiting_while_the_session_ends_does_not_wait_forever()
    {
        var channel = new SecureChannel(new FrameStream(new StuckStream()), new byte[32], new byte[32]);
        var stuck = channel.SendAsync(new byte[16], CancellationToken.None); // the other side stopped reading
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        var goodbye = channel.SendAsync(new byte[16], timeout.Token); // waits for the first one

        await channel.DisposeAsync(); // the other side said goodbye at the same moment

        var limit = Task.Delay(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(await Task.WhenAny(goodbye, limit) == goodbye, "the waiting send never ended");
        Assert.True(await Task.WhenAny(stuck, limit) == stuck, "the stuck send never ended");
        Assert.True(goodbye.IsFaulted || goodbye.IsCanceled);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cancelling_on_a_slow_network_stops_at_once_and_keeps_the_connection(bool upload)
    {
        _folder.CreateFile("pc/big.bin", "x");
        _folder.CreateFile("share/big.bin", "x");
        foreach (var file in new[] { _folder.Combine("pc", "big.bin"), _folder.Combine("share", "big.bin") })
        {
            await using var stream = File.Create(file);
            stream.SetLength(64L * 1024 * 1024);
        }

        await using var owner = TestDevices.CreateDesktop(_folder.Combine("data-phone"), settings: new DeviceSettings
        {
            DeviceId = "phone", GeneratedName = "RedOwlLake", SharedFolders = [_folder.Combine("share")],
            AllowPush = true, ConfirmEach = false,
        });
        owner.Connections.Start(0);
        await using var pc = TestDevices.CreateDesktop(_folder.Combine("data-pc"),
            settings: new DeviceSettings { DeviceId = "pc", GeneratedName = "BlueFoxRiver" });
        pc.Connections.Start(0);
        using var link = SlowLink.Start(owner.Connections.Port, 10 * 1024 * 1024);
        var request = new TaskCompletionSource<IncomingRequest>();
        owner.Connections.RequestReceived += (_, r) => { r.Accept(); request.TrySetResult(r); };
        await using var outgoing = await pc.ConnectAsync(
            new Peer("phone", "RedOwlLake", "", IPAddress.Loopback, link.Port), ViewMode.OnlyMe,
            TestContext.Current.CancellationToken);
        var code = (await request.Task.WaitAsync(Wait, TestContext.Current.CancellationToken)).Code;
        var session = (await outgoing.SubmitCodeAsync(code, TestContext.Current.CancellationToken)).Session!;
        var share = Assert.Single(await session.GetSharesAsync(TestContext.Current.CancellationToken));
        var target = _folder.Combine("in");
        Directory.CreateDirectory(target);

        using var cancel = new CancellationTokenSource();
        var transfer = upload
            ? pc.PushAsync(session, new FileRef(_folder.Combine("pc")), ["big.bin"], share.Id, "", Overwrite, null, cancel.Token)
            : pc.PullAsync(session, share.Id, "", ["big.bin"], new FileRef(target), Overwrite, null, cancel.Token);
        await Task.Delay(1500, TestContext.Current.CancellationToken);
        var clock = Stopwatch.StartNew();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => transfer);
        var took = clock.Elapsed;

        Assert.True(took < TimeSpan.FromSeconds(1), $"cancelling took {took.TotalSeconds:0.00} s");
        Assert.Single(await session.GetSharesAsync(TestContext.Current.CancellationToken));
        Assert.True(session.IsActive);
    }

    /// <summary>A connection whose other side stopped reading: writing never finishes, until it is closed.</summary>
    private sealed class StuckStream : Stream
    {
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => 0;
        public override long Position { get => 0; set => throw new NotSupportedException(); }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await _closed.Task.WaitAsync(cancellationToken);
            throw new ObjectDisposedException(nameof(StuckStream));
        }

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            _closed.TrySetResult();
            base.Dispose(disposing);
        }
    }

    /// <summary>A stream that takes its time to write, as a socket on a slow network, and stops when cancelled.</summary>
    private sealed class SlowStream(Stream inner) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            for (var at = 0; at < buffer.Length; at += 64 * 1024)
            {
                await Task.Delay(2, cancellationToken);
                inner.Write(buffer.Span[at..Math.Min(buffer.Length, at + 64 * 1024)]);
            }
        }

        public override void Write(byte[] buffer, int offset, int count) =>
            WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
