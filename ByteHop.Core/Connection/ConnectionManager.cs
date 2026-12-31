using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using ByteHop.Core.Discovery;
using ByteHop.Core.Naming;
using ByteHop.Core.Sessions;

namespace ByteHop.Core.Connection;

/// <summary>What a device tells the other one about itself when pairing.</summary>
/// <param name="DeviceKey">Private key from <see cref="Connection.DeviceKey"/>; without it the device proves nothing.</param>
public sealed record LocalIdentity(string DeviceId, string Name, string MachineName, string Platform,
    byte[]? DeviceKey = null);

/// <summary>
/// Accepts and makes connections. Only one session at a time: further requests are refused with
/// <see cref="DenialReason.Busy"/>. Requests from outside the private address ranges are refused.
/// </summary>
public sealed class ConnectionManager : IAsyncDisposable
{
    public const int ProtocolVersion = 1;

    /// <summary>How long a device is locked out after three wrong codes.</summary>
    public static readonly TimeSpan Lockout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Connections that have not paired yet, handled at the same time. Only one pairing can run anyway;
    /// the rest only wait to be turned down, and a flood of them must not take up threads and memory.
    /// </summary>
    internal const int MaxOpenHandshakes = 16;

    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(15);

    /// <summary>Window for <see cref="RequestsPerWindow"/>.</summary>
    private static readonly TimeSpan RequestWindow = TimeSpan.FromMinutes(1);

    private readonly Func<LocalIdentity> _identity;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _lockedUntil = new();
    private readonly Dictionary<string, Queue<DateTimeOffset>> _recentRequests = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly object _stateLock = new();
    private TcpListener? _listener;
    private Task? _acceptLoop;
    private Session? _session;
    private bool _busyPairing;
    private int _openHandshakes;

    /// <param name="identity">Returns this device's current name and id.</param>
    /// <param name="time">Clock for code lifetime and lockout.</param>
    public ConnectionManager(Func<LocalIdentity> identity, TimeProvider? time = null)
    {
        _identity = identity;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Another device asks to connect; raised on a background thread.</summary>
    public event EventHandler<IncomingRequest>? RequestReceived;

    /// <summary>A session began, on this or the other side's initiative; raised on a background thread.</summary>
    public event EventHandler<Session>? SessionStarted;

    /// <summary>Answers the other device's requests within a session; set by the device.</summary>
    internal SessionRequestHandler? RequestHandler { get; set; }

    /// <summary>
    /// Requests one address may make per minute. Each request shows a dialog and goes into the log, and anyone
    /// in the network can send them; a few more than a person retrying by hand are let through.
    /// </summary>
    internal int RequestsPerWindow { get; init; } = 6;

    /// <summary>How long a code is valid; shorter only in tests.</summary>
    internal TimeSpan CodeLifetime { get; init; } = IncomingRequest.CodeLifetime;

    /// <summary>Port this device listens on, once started.</summary>
    public int Port { get; private set; }

    /// <summary>
    /// Offers raw pieces when pairing (<see cref="WireMessage.BinaryData"/>). Off only in tests, to talk the way
    /// older versions do.
    /// </summary>
    internal bool OffersRawPieces { get; set; } = true;

    public Session? ActiveSession
    {
        get
        {
            lock (_stateLock)
            {
                return _session is { IsActive: true } ? _session : null;
            }
        }
    }

    /// <summary>
    /// Starts listening on <paramref name="preferredPort"/>, or on any free port if that one is taken.
    /// </summary>
    public void Start(int preferredPort)
    {
        if (_listener is not null)
        {
            return;
        }

        var listener = new TcpListener(IPAddress.Any, preferredPort);
        try
        {
            listener.Start();
        }
        catch (SocketException)
        {
            listener = new TcpListener(IPAddress.Any, 0);
            listener.Start();
        }

        _listener = listener;
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _acceptLoop = Task.Run(() => AcceptLoopAsync(listener, _stop.Token));
    }

    /// <summary>
    /// Sends a connection request. The other device then shows a code, which goes into
    /// <see cref="OutgoingConnection.SubmitCodeAsync"/>.
    /// </summary>
    /// <exception cref="RequestDeniedException">The other device refused at once, for example because it is busy.</exception>
    /// <exception cref="IOException">The other device cannot be reached.</exception>
    public async Task<OutgoingConnection> ConnectAsync(Peer peer, ViewMode mode, CancellationToken cancellationToken = default)
    {
        if (!PrivateNetwork.IsPrivate(peer.Address))
        {
            throw new RequestDeniedException(DenialReason.OutsideShare, "Only devices in the local network.");
        }

        lock (_stateLock)
        {
            if (_session is { IsActive: true } || _busyPairing)
            {
                throw new InvalidOperationException("This device is already connecting or connected.");
            }

            _busyPairing = true;
        }

        var handedOver = false;
        // Every request waits for its answer: without NoDelay, Nagle and delayed acknowledgements add about
        // 40 ms to each piece and cap a transfer at some 20 MB/s.
        var client = new TcpClient(peer.Address.AddressFamily) { NoDelay = true };
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(HandshakeTimeout);
            try
            {
                await client.ConnectAsync(peer.Address, peer.Port, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is SocketException or OperationCanceledException)
            {
                throw new IOException($"{peer.Name} is not reachable.", e);
            }

            var frames = new FrameStream(client.GetStream());
            var me = _identity();
            var key = PairingCrypto.CreateKey();
            var self = new PairingParticipant(me.DeviceId, PairingCrypto.PublicKey(key), PairingCrypto.NewNonce());

            await new WireMessage
            {
                Type = WireMessage.Hello,
                Version = ProtocolVersion,
                BinaryData = OffersRawPieces ? true : null,
                DeviceId = me.DeviceId,
                Name = me.Name,
                MachineName = me.MachineName,
                Platform = me.Platform,
                Mode = mode.ToString(),
                Commit = PairingCrypto.Commit(self.PublicKey, self.Nonce),
            }.SendAsync(frames, timeout.Token).ConfigureAwait(false);

            var reply = await WireMessage.ReadAsync(frames, timeout.Token).ConfigureAwait(false)
                        ?? throw new IOException("The other device closed the connection.");
            if (reply.Type == WireMessage.Denied)
            {
                throw new RequestDeniedException(OutgoingConnection.ParseReason(reply.Reason));
            }

            if (reply is not { Type: WireMessage.Keys, PublicKey: { } otherKey, Nonce: { } otherNonce, DeviceId: { } otherId }
                || !IsUsableDeviceId(otherId))
            {
                throw new IOException("Unexpected answer.");
            }

            var other = new PairingParticipant(otherId, otherKey, otherNonce);
            if (peer.IsAddressOnly || otherId != peer.Id)
            {
                // Typed in by hand, or another device answers at the address the chosen one announced: the answer
                // says which device it is, so nothing goes on under the chosen one's name. Connecting stays
                // possible; the dialog warns.
                var name = string.IsNullOrWhiteSpace(reply.Name) ? (peer.IsAddressOnly ? peer.Name : otherId) : reply.Name;
                peer = new Peer(otherId, name, reply.MachineName ?? string.Empty, peer.Address, peer.Port,
                    reply.Platform ?? string.Empty);
            }

            var commit = PairingCrypto.Commit(self.PublicKey, self.Nonce);
            var otherDeviceKey = Connection.DeviceKey.Verify(reply.DeviceKey, "responder",
                PairingCrypto.ResponderProof(commit, me.DeviceId, other), reply.DeviceSignature)
                ? reply.DeviceKey
                : null;

            var transcript = PairingCrypto.Transcript(self, other, mode.ToString());
            await new WireMessage
            {
                Type = WireMessage.Reveal,
                PublicKey = self.PublicKey,
                Nonce = self.Nonce,
                DeviceKey = me.DeviceKey is { } ownKey ? Connection.DeviceKey.PublicKeyOf(ownKey) : null,
                DeviceSignature = me.DeviceKey is { } signer ? Connection.DeviceKey.Sign(signer, "initiator", transcript) : null,
            }.SendAsync(frames, timeout.Token).ConfigureAwait(false);

            var connection = new OutgoingConnection(frames, key, self, other, peer, mode, OnSessionStarted, ReleasePairing,
                RequestHandler) { PeerDeviceKey = otherDeviceKey, PeerFastPieces = reply.BinaryData == true };
            handedOver = true;
            return connection;
        }
        catch (OperationCanceledException e) when (!cancellationToken.IsCancellationRequested)
        {
            throw new IOException($"{peer.Name} did not answer.", e);
        }
        catch (InvalidDataException e)
        {
            throw new IOException("Unexpected answer.", e);
        }
        finally
        {
            if (!handedOver)
            {
                client.Dispose();
                ReleasePairing();
            }
        }
    }

    /// <summary>Lets the next request through after a request ended without a session.</summary>
    private void ReleasePairing()
    {
        lock (_stateLock)
        {
            _busyPairing = false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        _listener?.Stop();
        if (ActiveSession is { } session)
        {
            await session.DisconnectAsync().ConfigureAwait(false);
        }

        if (_acceptLoop is not null)
        {
            try
            {
                await _acceptLoop.ConfigureAwait(false);
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException)
            {
            }
        }
    }

    private void OnSessionStarted(Session session)
    {
        lock (_stateLock)
        {
            _session = session;
            _busyPairing = false;
        }

        SessionStarted?.Invoke(this, session);
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                client.NoDelay = true;
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException or OperationCanceledException)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                continue;
            }

            if (Interlocked.Increment(ref _openHandshakes) > MaxOpenHandshakes)
            {
                Interlocked.Decrement(ref _openHandshakes);
                client.Dispose();
                continue;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await HandleIncomingAsync(client, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    Interlocked.Decrement(ref _openHandshakes);
                }
            }, CancellationToken.None);
        }
    }

    private async Task HandleIncomingAsync(TcpClient client, CancellationToken cancellationToken)
    {
        var handedOver = false;
        var claimed = false;
        IncomingRequest? request = null;
        var remote = ((IPEndPoint)client.Client.RemoteEndPoint!).Address;
        var frames = new FrameStream(client.GetStream());
        try
        {
            if (!PrivateNetwork.IsPrivate(remote))
            {
                return;
            }

            using var handshake = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            handshake.CancelAfter(HandshakeTimeout);

            var hello = await WireMessage.ReadAsync(frames, handshake.Token).ConfigureAwait(false);
            if (hello is not { Type: WireMessage.Hello, DeviceId: { } otherId, Commit: { } commit, Mode: { } modeText }
                || !Enum.TryParse<ViewMode>(modeText, out var mode) || !Enum.IsDefined(mode)
                || !IsUsableDeviceId(otherId))
            {
                return;
            }

            if (hello.Version != ProtocolVersion)
            {
                await Deny(frames, DenialReason.NoAnswer, handshake.Token).ConfigureAwait(false);
                return;
            }

            if ((_lockedUntil.TryGetValue(remote.ToString(), out var until) && until > _time.GetUtcNow())
                || !TakeRequestSlot(remote))
            {
                await Deny(frames, DenialReason.Locked, handshake.Token).ConfigureAwait(false);
                return;
            }

            lock (_stateLock)
            {
                if (_session is not { IsActive: true } && !_busyPairing)
                {
                    _busyPairing = true;
                    claimed = true;
                }
            }

            if (!claimed)
            {
                await Deny(frames, DenialReason.Busy, handshake.Token).ConfigureAwait(false);
                return;
            }

            var me = _identity();
            using var key = PairingCrypto.CreateKey();
            var self = new PairingParticipant(me.DeviceId, PairingCrypto.PublicKey(key), PairingCrypto.NewNonce());
            await new WireMessage
            {
                Type = WireMessage.Keys,
                BinaryData = OffersRawPieces ? true : null,
                DeviceId = me.DeviceId,
                Name = me.Name,
                MachineName = me.MachineName,
                Platform = me.Platform,
                PublicKey = self.PublicKey,
                Nonce = self.Nonce,
                DeviceKey = me.DeviceKey is { } ownKey ? Connection.DeviceKey.PublicKeyOf(ownKey) : null,
                DeviceSignature = me.DeviceKey is { } signer
                    ? Connection.DeviceKey.Sign(signer, "responder", PairingCrypto.ResponderProof(commit, otherId, self))
                    : null,
            }.SendAsync(frames, handshake.Token).ConfigureAwait(false);

            var reveal = await WireMessage.ReadAsync(frames, handshake.Token).ConfigureAwait(false);
            if (reveal is not { Type: WireMessage.Reveal, PublicKey: { } otherKey, Nonce: { } otherNonce }
                || !PairingCrypto.CommitMatches(commit, otherKey, otherNonce))
            {
                return; // the commitment does not match: someone is tampering
            }

            var other = new PairingParticipant(otherId, otherKey, otherNonce);
            var transcript = PairingCrypto.Transcript(other, self, mode.ToString());
            var peer = new Peer(otherId, Clip(hello.Name, otherId), Clip(hello.MachineName, string.Empty), remote, 0,
                Clip(hello.Platform, string.Empty));
            var otherDeviceKey = Connection.DeviceKey.Verify(reveal.DeviceKey, "initiator", transcript, reveal.DeviceSignature)
                ? reveal.DeviceKey
                : null;
            request = new IncomingRequest(peer, mode, PairingCrypto.Code(transcript),
                _time.GetUtcNow() + CodeLifetime)
            {
                PeerDeviceKey = otherDeviceKey, PeerFastPieces = hello.BinaryData == true,
            };
            RequestReceived?.Invoke(this, request);

            var outcome = await AwaitCodeAsync(frames, request, key, other, transcript, cancellationToken)
                .ConfigureAwait(false);
            handedOver = outcome == IncomingRequestOutcome.Accepted;
            request.Finish(outcome);
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException
                                      or InvalidDataException or ObjectDisposedException or CryptographicException)
        {
            request?.Finish(IncomingRequestOutcome.Cancelled);
        }
        finally
        {
            if (!handedOver)
            {
                await frames.DisposeAsync().ConfigureAwait(false);
                client.Dispose();
                if (claimed)
                {
                    ReleasePairing();
                }
            }
        }
    }

    private async Task<IncomingRequestOutcome> AwaitCodeAsync(FrameStream frames, IncomingRequest request,
        ECDiffieHellman key, PairingParticipant other, byte[] transcript, CancellationToken cancellationToken)
    {
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, request.RejectToken);
        wait.CancelAfter(request.ExpiresAt - _time.GetUtcNow());
        var wrongCodes = 0;

        while (true)
        {
            WireMessage? message;
            try
            {
                message = await WireMessage.ReadAsync(frames, wait.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                var rejected = request.RejectToken.IsCancellationRequested;
                await Deny(frames, rejected ? DenialReason.RejectedByUser : DenialReason.Expired, CancellationToken.None)
                    .ConfigureAwait(false);
                return rejected ? IncomingRequestOutcome.Rejected : IncomingRequestOutcome.Expired;
            }

            switch (message)
            {
                case null:
                    return IncomingRequestOutcome.Cancelled;

                case { Type: WireMessage.WrongCode }:
                    // Counted here: the number the other device sends is only its say.
                    request.OnWrongCode(++wrongCodes);
                    if (wrongCodes >= OutgoingConnection.MaxAttempts)
                    {
                        PruneLockouts();
                        _lockedUntil[request.Peer.Address.ToString()] = _time.GetUtcNow() + Lockout;
                        return IncomingRequestOutcome.TooManyWrongCodes;
                    }

                    break;

                case { Type: WireMessage.Confirm, Mac: { } mac }:
                    var keys = PairingCrypto.DeriveKeys(key, other.PublicKey, transcript);
                    if (!PairingCrypto.ConfirmationMatches(keys, "initiator", transcript, mac))
                    {
                        return IncomingRequestOutcome.Cancelled;
                    }

                    // The code is no secret, so without the user's yes here there is no session.
                    request.OnCodeEntered();
                    try
                    {
                        await request.AcceptedTask.WaitAsync(wait.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        var turnedDown = request.RejectToken.IsCancellationRequested;
                        await Deny(frames, turnedDown ? DenialReason.RejectedByUser : DenialReason.Expired,
                            CancellationToken.None).ConfigureAwait(false);
                        return turnedDown ? IncomingRequestOutcome.Rejected : IncomingRequestOutcome.Expired;
                    }

                    await new WireMessage { Type = WireMessage.Accepted, Mac = PairingCrypto.Confirmation(keys, "responder", transcript) }
                        .SendAsync(frames, cancellationToken).ConfigureAwait(false);
                    var session = new Session(new SecureChannel(frames, keys.ResponderToInitiator, keys.InitiatorToResponder),
                        request.Peer, request.Mode, isInitiator: false, RequestHandler)
                    {
                        PeerDeviceKey = request.PeerDeviceKey, FastPieces = request.PeerFastPieces,
                    };
                    OnSessionStarted(session);
                    session.Start();
                    return IncomingRequestOutcome.Accepted;

                default:
                    return IncomingRequestOutcome.Cancelled;
            }
        }
    }

    private static async Task Deny(FrameStream frames, DenialReason reason, CancellationToken cancellationToken)
    {
        try
        {
            await new WireMessage { Type = WireMessage.Denied, Reason = reason.ToString() }
                .SendAsync(frames, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    /// <summary>
    /// A device id as it is kept and shown: not empty and unchanged by <see cref="DeviceName.Limit"/>. Otherwise
    /// two different ids could end up as the same one, or a device as one known only by its address.
    /// </summary>
    internal static bool IsUsableDeviceId(string id) => id.Length > 0 && DeviceName.Limit(id, 64) == id;

    /// <summary>Counts a request of <paramref name="remote"/>; false if it made too many within the last minute.</summary>
    private bool TakeRequestSlot(IPAddress remote)
    {
        var now = _time.GetUtcNow();
        lock (_recentRequests)
        {
            foreach (var stale in _recentRequests.Where(entry => entry.Value.All(at => at <= now - RequestWindow))
                         .Select(entry => entry.Key).ToList())
            {
                _recentRequests.Remove(stale);
            }

            if (!_recentRequests.TryGetValue(remote.ToString(), out var times))
            {
                times = new Queue<DateTimeOffset>();
                _recentRequests[remote.ToString()] = times;
            }

            while (times.Count > 0 && times.Peek() <= now - RequestWindow)
            {
                times.Dequeue();
            }

            if (times.Count >= RequestsPerWindow)
            {
                return false;
            }

            times.Enqueue(now);
            return true;
        }
    }

    /// <summary>Forgets lockouts that ran out, so the list does not grow with every address ever locked out.</summary>
    private void PruneLockouts()
    {
        var now = _time.GetUtcNow();
        foreach (var expired in _lockedUntil.Where(entry => entry.Value <= now).Select(entry => entry.Key).ToList())
        {
            _lockedUntil.TryRemove(expired, out _);
        }
    }

    private static string Clip(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        return value.Length > 100 ? value[..100] : value;
    }
}
