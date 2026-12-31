using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using ByteHop.Core.Sessions;

namespace ByteHop.Core.Discovery;

/// <summary>
/// Announces this device and finds others in the local network via mDNS/DNS-SD (RFC 6762, 6763),
/// IPv4 only. Answers queries for <see cref="LocalService.ServiceType"/>, asks for it at start and
/// then regularly, and forgets devices that stop answering.
/// </summary>
/// <remarks>
/// Events are raised on a background thread; the user interface has to switch to its own thread.
/// On Android the caller must hold a Wi-Fi multicast lock, otherwise no packets arrive.
/// </remarks>
public sealed class MdnsServiceDiscovery : IAsyncDisposable
{
    public const int MdnsPort = 5353;

    /// <summary>How long others may keep our announcement.</summary>
    public static readonly TimeSpan RecordTtl = TimeSpan.FromSeconds(60);

    /// <summary>How often we ask for other devices once the start-up queries are done.</summary>
    public static readonly TimeSpan QueryInterval = TimeSpan.FromSeconds(15);

    private static readonly IPAddress MulticastGroup = IPAddress.Parse("224.0.0.251");
    private static readonly IPEndPoint MulticastEndPoint = new(MulticastGroup, MdnsPort);
    private static readonly TimeSpan[] StartupQueryDelays =
        [TimeSpan.Zero, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)];

    private readonly LocalService _self;
    private readonly TimeProvider _time;
    private readonly PeerTable _table;
    private readonly object _tableLock = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly CancellationTokenSource _stop = new();

    private Socket? _socket;
    private IReadOnlyList<IPAddress> _interfaces = [];
    private Task? _receiveLoop;
    private Task? _queryLoop;

    /// <param name="maxPeers">Most devices listed; see <see cref="PeerTable"/>.</param>
    public MdnsServiceDiscovery(LocalService self, TimeProvider? time = null, Func<int>? maxPeers = null)
    {
        _self = self;
        _time = time ?? TimeProvider.System;
        _table = new PeerTable(self.Id, maxPeers);
    }

    public event EventHandler<PeerChange>? PeerChanged;

    public IReadOnlyList<Peer> Peers
    {
        get
        {
            lock (_tableLock)
            {
                return _table.Peers;
            }
        }
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_socket is not null)
        {
            throw new InvalidOperationException("Discovery is already running.");
        }

        _interfaces = PrivateNetwork.LocalIPv4Addresses();
        _socket = OpenSocket(_interfaces);
        _receiveLoop = Task.Run(() => ReceiveLoopAsync(_stop.Token), CancellationToken.None);

        try
        {
            await AnnounceAsync(RecordTtl, cancellationToken).ConfigureAwait(false);
        }
        catch (SocketException e)
        {
            throw new NetworkStartException(NetworkStep.Announce, e);
        }
        _queryLoop = Task.Run(() => QueryLoopAsync(_stop.Token), CancellationToken.None);
    }

    /// <summary>Asks for other devices right away, for example when the user refreshes the list.</summary>
    public Task QueryAsync(CancellationToken cancellationToken = default)
    {
        var query = new DnsMessage
        {
            Questions = { new DnsQuestion(LocalService.ServiceType, DnsType.Ptr) },
        };
        return SendAsync(query.ToBytes(), cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (_socket is not null)
        {
            try
            {
                // Goodbye: a TTL of zero lets the others remove us at once.
                await AnnounceAsync(TimeSpan.Zero, CancellationToken.None).ConfigureAwait(false);
            }
            catch (SocketException)
            {
                // The network may already be gone.
            }
        }

        await _stop.CancelAsync().ConfigureAwait(false);
        _socket?.Dispose();

        foreach (var loop in new[] { _receiveLoop, _queryLoop }.OfType<Task>())
        {
            try
            {
                await loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }

        _stop.Dispose();
        _sendLock.Dispose();
    }

    private static Socket OpenSocket(IReadOnlyList<IPAddress> interfaces)
    {
        Socket socket = null!;
        NetworkStartException.Run(NetworkStep.OpenSocket,
            () => socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp));
        try
        {
            NetworkStartException.Run(NetworkStep.Bind, () =>
            {
                // Other mDNS responders (Windows, Avahi, Android) use the same port.
                socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                socket.Bind(new IPEndPoint(IPAddress.Any, MdnsPort));
                socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
                socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastLoopback, true);
            });

            if (interfaces.Count == 0)
            {
                NetworkStartException.Run(NetworkStep.JoinGroup, () =>
                    socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership,
                        new MulticastOption(MulticastGroup)));
            }

            foreach (var address in interfaces)
            {
                try
                {
                    socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership,
                        new MulticastOption(MulticastGroup, address));
                }
                catch (SocketException)
                {
                    // One unsuitable interface (VPN, virtual adapter) must not stop the others.
                }
            }

            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private async Task ReceiveLoopAsync(CancellationToken cancellationToken)
    {
        var buffer = new byte[9000];
        while (!cancellationToken.IsCancellationRequested)
        {
            SocketReceiveFromResult result;
            try
            {
                result = await _socket!.ReceiveFromAsync(buffer, SocketFlags.None,
                    new IPEndPoint(IPAddress.Any, 0), cancellationToken).ConfigureAwait(false);
            }
            catch (SocketException)
            {
                continue; // e.g. ICMP "port unreachable" reported on Windows
            }

            DnsMessage message;
            try
            {
                message = DnsMessage.Parse(buffer.AsSpan(0, result.ReceivedBytes));
            }
            catch (FormatException)
            {
                continue;
            }

            var source = ((IPEndPoint)result.RemoteEndPoint).Address;
            if (message.IsResponse)
            {
                HandleResponse(message, source);
            }
            else if (IsAskingForUs(message) && PrivateNetwork.IsPrivate(source))
            {
                _ = AnswerAsync(cancellationToken);
            }
        }
    }

    private void HandleResponse(DnsMessage message, IPAddress source)
    {
        IReadOnlyList<PeerChange> changes;
        lock (_tableLock)
        {
            changes = _table.Apply(message, source, _time.GetUtcNow());
        }

        Raise(changes);
    }

    private bool IsAskingForUs(DnsMessage message) =>
        message.Questions.Any(question =>
            (LocalService.IsServiceType(question.Name) && question.Type is DnsType.Ptr or DnsType.Any)
            || string.Equals(question.Name, _self.InstanceName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(question.Name, _self.HostName, StringComparison.OrdinalIgnoreCase));

    private async Task AnswerAsync(CancellationToken cancellationToken)
    {
        try
        {
            // RFC 6762, 6.: answers to shared records wait 20–120 ms so responders do not collide.
            await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(20, 121)), _time, cancellationToken)
                .ConfigureAwait(false);
            await AnnounceAsync(RecordTtl, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException)
        {
        }
    }

    private async Task QueryLoopAsync(CancellationToken cancellationToken)
    {
        foreach (var delay in StartupQueryDelays)
        {
            await Task.Delay(delay, _time, cancellationToken).ConfigureAwait(false);
            await TrySendQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        var nextQuery = _time.GetUtcNow() + QueryInterval;
        while (!cancellationToken.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), _time, cancellationToken).ConfigureAwait(false);

            IReadOnlyList<PeerChange> expired;
            lock (_tableLock)
            {
                expired = _table.Expire(_time.GetUtcNow());
            }

            Raise(expired);

            if (_time.GetUtcNow() >= nextQuery)
            {
                await TrySendQueryAsync(cancellationToken).ConfigureAwait(false);
                nextQuery = _time.GetUtcNow() + QueryInterval;
            }
        }
    }

    private async Task TrySendQueryAsync(CancellationToken cancellationToken)
    {
        try
        {
            await QueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (SocketException)
        {
            // Network temporarily away (Wi-Fi switching); the next round tries again.
        }
    }

    private Task AnnounceAsync(TimeSpan ttl, CancellationToken cancellationToken)
    {
        var addresses = PrivateNetwork.LocalIPv4Addresses();
        var response = new DnsMessage { IsResponse = true };
        response.Records.AddRange(_self.ToRecords(addresses, (uint)ttl.TotalSeconds));
        return SendAsync(response.ToBytes(), cancellationToken);
    }

    /// <summary>Sends the packet once on every interface, so devices on each network hear it.</summary>
    private async Task SendAsync(byte[] packet, CancellationToken cancellationToken)
    {
        var socket = _socket ?? throw new InvalidOperationException("Discovery has not been started.");
        await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_interfaces.Count == 0)
            {
                await socket.SendToAsync(packet, SocketFlags.None, MulticastEndPoint, cancellationToken)
                    .ConfigureAwait(false);
                return;
            }

            SocketException? lastError = null;
            var sent = false;
            foreach (var address in _interfaces)
            {
                try
                {
                    socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface,
                        address.GetAddressBytes());
                    await socket.SendToAsync(packet, SocketFlags.None, MulticastEndPoint, cancellationToken)
                        .ConfigureAwait(false);
                    sent = true;
                }
                catch (SocketException e)
                {
                    lastError = e;
                }
            }

            if (!sent && lastError is not null)
            {
                throw lastError;
            }
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private void Raise(IEnumerable<PeerChange> changes)
    {
        foreach (var change in changes)
        {
            PeerChanged?.Invoke(this, change);
        }
    }
}
