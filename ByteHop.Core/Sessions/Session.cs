using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using ByteHop.Core.Connection;
using ByteHop.Core.Devices;
using ByteHop.Core.Files;

namespace ByteHop.Core.Sessions;

public enum SessionEndReason
{
    /// <summary>This device disconnected.</summary>
    Local,

    /// <summary>The other device disconnected.</summary>
    Remote,

    /// <summary>The connection broke off, for example because the other device left the network.</summary>
    Lost,
}

/// <summary>A folder the other device shares.</summary>
public sealed record RemoteShare(string Id, string Name);

/// <summary>A folder of the other device; <see cref="IsReadOnly"/> for system folders, where nothing may be put or deleted.</summary>
public sealed record RemoteFolder(IReadOnlyList<FileEntry> Entries, bool IsReadOnly);

/// <summary>What the other device allows; known after its share list arrived.</summary>
public sealed record RemotePermissions(bool AllowPush, bool AllowDelete, bool ConfirmEach);

/// <summary>A file or folder of a transfer, with its path relative to the chosen folder.</summary>
public sealed record TransferItem(string Path, bool IsFolder, long Size, DateTimeOffset Modified);

/// <summary>A piece of a file; <see cref="Hash"/> is the SHA-256 of the whole file and comes with the last piece.</summary>
public sealed record FilePiece(byte[] Data, byte[]? Hash);

/// <summary>A started transfer: its ticket and the files it covers.</summary>
/// <param name="ContinueAt">Uploads only: files that arrived partly before, with the number of bytes there.</param>
public sealed record TransferTicketInfo(string Ticket, IReadOnlyList<TransferItem> Items,
    IReadOnlyDictionary<string, long>? ContinueAt = null);

/// <summary>Answers requests that arrive from the other device; implemented by the device.</summary>
internal delegate Task<WireMessage> SessionRequestHandler(Session session, WireMessage request,
    CancellationToken cancellationToken);

/// <summary>
/// A connection between exactly two devices. It lasts until one side disconnects; every message
/// travels encrypted.
/// </summary>
public sealed class Session : IAsyncDisposable
{
    /// <summary>How often an otherwise idle session shows it is still alive.</summary>
    public static readonly TimeSpan PingInterval = TimeSpan.FromSeconds(15);

    /// <summary>A session that hears nothing for this long counts as lost.</summary>
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(45);

    /// <summary>How long a request waits for its answer.</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    /// <summary>How long a request waits that the other user may have to confirm first.</summary>
    public static readonly TimeSpan ConfirmedRequestTimeout = Device.ApprovalTimeout + TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long a piece of a file may take. Several large pieces are under way at once, and on a weak WLAN of
    /// 0.5 MB/s the last of them needs more than half a minute; a connection that stalls ends after
    /// <see cref="IdleTimeout"/> anyway.
    /// </summary>
    public static readonly TimeSpan PieceTimeout = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Requests of the other device answered at the same time. More wait unread in the connection, so a device
    /// that sends requests without reading the answers cannot fill this device's memory.
    /// </summary>
    private const int MaxAnswering = 16;

    private readonly SecureChannel _channel;
    private readonly SessionRequestHandler? _handler;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<WireMessage>> _pending = new();
    private readonly SemaphoreSlim _answering = new(MaxAnswering, MaxAnswering);
    private int _nextRequestId;
    private int _ended;
    private Task? _receiveLoop;
    private Task? _pingLoop;

    internal Session(SecureChannel channel, Peer peer, ViewMode mode, bool isInitiator,
        SessionRequestHandler? handler = null)
    {
        _channel = channel;
        _handler = handler;
        Peer = peer;
        Mode = mode;
        IsInitiator = isInitiator;
    }

    /// <summary>Raised once, on a background thread, when the session ends for any reason.</summary>
    public event EventHandler<SessionEndReason>? Ended;

    /// <summary>
    /// The delete mode on the other device changed; the value is the time left, zero when it ended.
    /// Raised on a background thread.
    /// </summary>
    public event EventHandler<TimeSpan>? OtherDeleteModeChanged;

    /// <summary>
    /// The other device changed what it allows during the session; <see cref="OtherPermissions"/> holds the
    /// new values. Raised on a background thread.
    /// </summary>
    public event EventHandler<RemotePermissions>? OtherPermissionsChanged;

    /// <summary>The other device added or removed a share; ask <see cref="GetSharesAsync"/> again. Raised on a background thread.</summary>
    public event EventHandler? OtherSharesChanged;

    /// <summary>This device's id for the session, used in its activity log.</summary>
    public string Id { get; } = Guid.NewGuid().ToString("N");

    public Peer Peer { get; }

    public ViewMode Mode { get; }

    /// <summary>The other device's public device key as proven while pairing; <c>null</c> if it proved none.</summary>
    public byte[]? PeerDeviceKey { get; internal init; }

    /// <summary>
    /// The other device takes pieces as raw bytes (<see cref="WireMessage.ToFrame"/>), larger and several at once;
    /// false for older versions.
    /// </summary>
    public bool FastPieces { get; internal init; }

    /// <summary>True on the device that asked for the connection.</summary>
    public bool IsInitiator { get; }

    /// <summary>This device may browse the other device's shares.</summary>
    public bool CanSeeOtherShares => IsInitiator || Mode == ViewMode.Mutual;

    /// <summary>The other device may browse this device's shares.</summary>
    public bool OtherCanSeeMyShares => !IsInitiator || Mode == ViewMode.Mutual;

    public bool IsActive => Volatile.Read(ref _ended) == 0;

    /// <summary>What the other device allows, once its share list arrived.</summary>
    public RemotePermissions? OtherPermissions { get; private set; }

    /// <summary>The folders the other device shares.</summary>
    /// <exception cref="RequestDeniedException">The view mode hides them.</exception>
    /// <exception cref="IOException">The session ended or the other device did not answer.</exception>
    public async Task<IReadOnlyList<RemoteShare>> GetSharesAsync(CancellationToken cancellationToken = default)
    {
        var result = await RequestAsync(new WireMessage { Type = WireMessage.GetShares }, cancellationToken)
            .ConfigureAwait(false);
        OtherPermissions = new RemotePermissions(result.AllowPush == true, result.AllowDelete == true,
            result.ConfirmEach != false);
        return (result.Items ?? [])
            .Where(item => !string.IsNullOrEmpty(item.Id))
            .Select(item => new RemoteShare(item.Id!, item.Name))
            .ToList();
    }

    /// <summary>Contents of a folder in one of the other device's shares; folders first.</summary>
    /// <param name="path">Path inside the share with <c>/</c>; empty for the share itself.</param>
    /// <exception cref="RequestDeniedException">Hidden by the view mode, outside the share, or not found.</exception>
    /// <exception cref="IOException">The session ended or the other device did not answer.</exception>
    public async Task<IReadOnlyList<FileEntry>> ListAsync(string shareId, string path,
        CancellationToken cancellationToken = default) =>
        (await ListFolderAsync(shareId, path, cancellationToken).ConfigureAwait(false)).Entries;

    /// <summary>Like <see cref="ListAsync"/>, and whether the folder is read-only there.</summary>
    public async Task<RemoteFolder> ListFolderAsync(string shareId, string path,
        CancellationToken cancellationToken = default)
    {
        var result = await RequestAsync(new WireMessage { Type = WireMessage.List, Share = shareId, Path = path },
            cancellationToken).ConfigureAwait(false);
        return new RemoteFolder((result.Items ?? [])
            .Select(item => new FileEntry(item.Name, item.Folder, item.Size, item.Modified ?? DateTimeOffset.MinValue))
            .ToList(), result.ReadOnly == true);
    }

    /// <summary>
    /// Asks to fetch <paramref name="names"/> from a folder of the other device. Folders are expanded
    /// there. Waits while the other user confirms, if "confirm each" is on there.
    /// </summary>
    /// <param name="skipMissing">Continuing: names that are gone there are left out instead of refusing everything.</param>
    public async Task<TransferTicketInfo> StartPullAsync(string shareId, string folder, IReadOnlyList<string> names,
        CancellationToken cancellationToken = default, bool skipMissing = false)
    {
        var result = await RequestAsync(new WireMessage
        {
            Type = WireMessage.PullStart, Share = shareId, Path = folder, Names = names.ToList(),
            SkipMissing = skipMissing ? true : null,
        }, cancellationToken, ConfirmedRequestTimeout).ConfigureAwait(false);
        return new TransferTicketInfo(result.Ticket ?? throw new InvalidDataException("No ticket."), ToItems(result.Items));
    }

    /// <summary>
    /// A piece of a file of a pull transfer; empty at the end of the file. The piece that reaches the
    /// end carries the SHA-256 of the whole file.
    /// </summary>
    /// <param name="length">Bytes asked for; older versions always send <see cref="Device.TransferChunkSize"/>.</param>
    public async Task<FilePiece> ReadAsync(string ticket, string path, long offset, int? length = null,
        CancellationToken cancellationToken = default)
    {
        var result = await RequestAsync(new WireMessage
        {
            Type = WireMessage.Read, Ticket = ticket, Path = path, Offset = offset, Length = length,
        }, cancellationToken, PieceTimeout).ConfigureAwait(false);
        return new FilePiece(result.Data ?? [], result.Hash);
    }

    /// <summary>
    /// Announces an upload into a folder of the other device. Returns the ticket and the items whose
    /// name exists there already, with the size and date of the existing file.
    /// </summary>
    public async Task<TransferTicketInfo> StartPushAsync(string shareId, string folder, IReadOnlyList<TransferItem> items,
        CancellationToken cancellationToken = default)
    {
        var result = await RequestAsync(new WireMessage
        {
            Type = WireMessage.PushStart, Share = shareId, Path = folder,
            Items = items.Select(i => new WireEntry { Name = i.Path, Folder = i.IsFolder, Size = i.Size, Modified = i.Modified }).ToList(),
        }, cancellationToken).ConfigureAwait(false);
        var continueAt = (result.Continue ?? [])
            .Where(e => e.Offset is > 0)
            .ToDictionary(e => e.Name, e => e.Offset!.Value, StringComparer.Ordinal);
        return new TransferTicketInfo(result.Ticket ?? throw new InvalidDataException("No ticket."), ToItems(result.Items),
            continueAt);
    }

    /// <summary>
    /// Fixes which items are uploaded and how existing names are treated; waits while the other user
    /// confirms, if "confirm each" is on there.
    /// </summary>
    /// <param name="items">Path and mode: <c>null</c>, "overwrite" or "keep-both". Skipped items are left out.</param>
    public Task CommitPushAsync(string ticket, IReadOnlyList<(string Path, string? Mode)> items,
        CancellationToken cancellationToken = default) =>
        RequestAsync(new WireMessage
        {
            Type = WireMessage.PushCommit, Ticket = ticket,
            Items = items.Select(i => new WireEntry { Name = i.Path, Mode = i.Mode }).ToList(),
        }, cancellationToken, ConfirmedRequestTimeout);

    /// <summary>Sends a piece of a file of an upload; returns the name it got when it was the last piece.</summary>
    /// <param name="hash">With the last piece of a file: the SHA-256 of the whole file.</param>
    /// <exception cref="RequestDeniedException">With <see cref="DenialReason.Corrupted"/>: the file arrived different.</exception>
    public async Task<string?> WriteAsync(string ticket, string path, long offset, byte[] data, bool last,
        byte[]? hash = null, CancellationToken cancellationToken = default)
    {
        var result = await RequestAsync(new WireMessage
        {
            Type = WireMessage.Write, Ticket = ticket, Path = path, Offset = offset, Data = data, Last = last, Hash = hash,
        }, cancellationToken, PieceTimeout).ConfigureAwait(false);
        return result.Path;
    }

    /// <summary>
    /// A small square preview of an image in one of the other device's shares, as PNG; <c>null</c> when
    /// the file is no image the other device can read, or the request fails. Never asks the other user.
    /// </summary>
    public async Task<byte[]?> GetThumbnailAsync(string shareId, string path, int edge,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await RequestAsync(new WireMessage
            {
                Type = WireMessage.Thumbnail, Share = shareId, Path = path, Edge = edge,
            }, cancellationToken).ConfigureAwait(false);
            return result.Data is { Length: > 0 } data ? data : null;
        }
        catch (Exception e) when (e is RequestDeniedException or IOException)
        {
            return null;
        }
    }

    /// <summary>Ends a transfer; the other device drops unfinished pieces.</summary>
    /// <param name="complete">Every file arrived and passed the check (<see cref="WireMessage.Complete"/>).</param>
    public async Task EndTransferAsync(string ticket, bool complete = false)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await RequestAsync(new WireMessage { Type = WireMessage.TransferEnd, Ticket = ticket, Complete = complete ? true : null },
                    timeout.Token)
                .ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or RequestDeniedException or OperationCanceledException)
        {
            // The ticket ends with the session anyway.
        }
    }

    /// <summary>
    /// Deletes items in a folder of the other device; needs its delete mode. Returns the names that
    /// could not be deleted.
    /// </summary>
    public async Task<IReadOnlyList<string>> DeleteAsync(string shareId, string folder, IReadOnlyList<string> names,
        CancellationToken cancellationToken = default)
    {
        var result = await RequestAsync(new WireMessage
        {
            Type = WireMessage.Delete, Share = shareId, Path = folder, Names = names.ToList(),
        }, cancellationToken, ConfirmedRequestTimeout).ConfigureAwait(false);
        return result.Names ?? [];
    }

    /// <summary>Asks the other device to switch on its delete mode; returns how long it lasts.</summary>
    public async Task<TimeSpan> RequestDeleteModeAsync(CancellationToken cancellationToken = default)
    {
        var result = await RequestAsync(new WireMessage { Type = WireMessage.DeleteModeRequest }, cancellationToken,
            ConfirmedRequestTimeout).ConfigureAwait(false);
        return TimeSpan.FromSeconds(result.Seconds ?? 0);
    }

    /// <summary>Switches the other device's delete mode off.</summary>
    public Task EndDeleteModeAsync(CancellationToken cancellationToken = default) =>
        RequestAsync(new WireMessage { Type = WireMessage.DeleteModeEnd }, cancellationToken);

    /// <summary>Tells the other device about this device's delete mode.</summary>
    internal async Task NotifyDeleteModeAsync(TimeSpan remaining)
    {
        try
        {
            await SendAsync(new WireMessage
            {
                Type = WireMessage.DeleteModeState, Seconds = (int)Math.Ceiling(remaining.TotalSeconds),
            }).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException)
        {
        }
    }

    /// <summary>Tells the other device what this device allows now, right after a change in the settings.</summary>
    internal async Task NotifyPermissionsAsync(bool allowPush, bool allowDelete, bool confirmEach)
    {
        try
        {
            await SendAsync(new WireMessage
            {
                Type = WireMessage.PermissionsState, AllowPush = allowPush, AllowDelete = allowDelete,
                ConfirmEach = confirmEach,
            }).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException)
        {
        }
    }

    /// <summary>Tells the other device that this device's shares changed.</summary>
    internal async Task NotifySharesChangedAsync()
    {
        try
        {
            await SendAsync(new WireMessage { Type = WireMessage.SharesChanged }).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException)
        {
        }
    }

    private static IReadOnlyList<TransferItem> ToItems(List<WireEntry>? items) =>
        (items ?? []).Select(i => new TransferItem(i.Name, i.Folder, i.Size, i.Modified ?? DateTimeOffset.MinValue)).ToList();

    internal void Start()
    {
        _receiveLoop = Task.Run(() => ReceiveLoopAsync(_stop.Token));
        _pingLoop = Task.Run(() => PingLoopAsync(_stop.Token));
    }

    internal Task SendAsync(WireMessage message, CancellationToken cancellationToken = default) =>
        _channel.SendAsync(message.ToFrame(FastPieces), cancellationToken);

    /// <summary>Tells the other device and ends the session.</summary>
    public async Task DisconnectAsync()
    {
        if (!IsActive)
        {
            return;
        }

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await SendAsync(new WireMessage { Type = WireMessage.Bye }, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            // The other side is gone already; ending locally is all that is left.
        }

        await EndAsync(SessionEndReason.Local).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync() => await DisconnectAsync().ConfigureAwait(false);

    private async Task<WireMessage> RequestAsync(WireMessage request, CancellationToken cancellationToken,
        TimeSpan? timeout = null)
    {
        if (!IsActive)
        {
            throw new IOException("The session has ended.");
        }

        var id = Interlocked.Increment(ref _nextRequestId);
        request.RequestId = id;
        var answer = new TaskCompletionSource<WireMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = answer;
        try
        {
            await SendAsync(request, cancellationToken).ConfigureAwait(false);
            var result = await answer.Task.WaitAsync(timeout ?? RequestTimeout, cancellationToken).ConfigureAwait(false);
            if (result.Type == WireMessage.Error)
            {
                throw new RequestDeniedException(
                    Enum.TryParse<DenialReason>(result.Reason, out var reason) && Enum.IsDefined(reason)
                    && reason.ToString() == result.Reason
                        ? reason
                        : DenialReason.NotFound);
            }

            return result;
        }
        catch (TimeoutException e)
        {
            throw new IOException($"{Peer.Name} did not answer.", e);
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            throw new IOException("The session has ended.", e);
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private async Task AnswerAsync(WireMessage request, CancellationToken cancellationToken)
    {
        try
        {
            await AnswerCoreAsync(request, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _answering.Release();
        }
    }

    private async Task AnswerCoreAsync(WireMessage request, CancellationToken cancellationToken)
    {
        WireMessage answer;
        try
        {
            answer = _handler is null
                ? new WireMessage { Type = WireMessage.Error, Reason = nameof(DenialReason.NotFound) }
                : await _handler(this, request, cancellationToken).ConfigureAwait(false);
        }
        catch (RequestDeniedException denied)
        {
            answer = new WireMessage { Type = WireMessage.Error, Reason = denied.Reason.ToString() };
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Whatever went wrong, the other device gets an answer instead of waiting for one until it gives up.
            answer = new WireMessage { Type = WireMessage.Error, Reason = nameof(DenialReason.NotFound) };
        }

        answer.RequestId = request.RequestId;
        try
        {
            await SendAsync(answer, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            // The session ended while answering.
        }
    }

    private async Task ReceiveLoopAsync(CancellationToken cancellationToken)
    {
        var reason = SessionEndReason.Lost;
        var open = true;
        try
        {
            while (open && !cancellationToken.IsCancellationRequested)
            {
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                idle.CancelAfter(IdleTimeout);
                var bytes = await _channel.ReceiveAsync(idle.Token).ConfigureAwait(false);
                if (bytes is null)
                {
                    break; // closed without saying goodbye
                }

                var message = WireMessage.ParseFrame(bytes);
                switch (message.Type)
                {
                    case WireMessage.Bye:
                        reason = SessionEndReason.Remote;
                        open = false;
                        break;

                    case WireMessage.Result or WireMessage.Error when message.RequestId is { } id:
                        if (_pending.TryGetValue(id, out var waiting))
                        {
                            waiting.TrySetResult(message);
                        }

                        break;

                    case WireMessage.DeleteModeState:
                        // A day at most: the other device's say is shown as a countdown here, nothing more.
                        OtherDeleteModeChanged?.Invoke(this, TimeSpan.FromSeconds(Math.Clamp(message.Seconds ?? 0, 0, 86_400)));
                        break;

                    case WireMessage.PermissionsState:
                        var permissions = new RemotePermissions(message.AllowPush == true, message.AllowDelete == true,
                            message.ConfirmEach != false);
                        OtherPermissions = permissions;
                        OtherPermissionsChanged?.Invoke(this, permissions);
                        break;

                    case WireMessage.SharesChanged:
                        OtherSharesChanged?.Invoke(this, EventArgs.Empty);
                        break;

                    case not (WireMessage.Ping or WireMessage.Result or WireMessage.Error) when message.RequestId is not null:
                        // Answered side by side; pieces of an upload put themselves in order (Device.WriteHereAsync).
                        await _answering.WaitAsync(cancellationToken).ConfigureAwait(false);
                        _ = Task.Run(() => AnswerAsync(message, cancellationToken), CancellationToken.None);
                        break;

                    // A ping needs no answer; unknown messages from a newer version are ignored.
                }
            }
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException
                                      or ObjectDisposedException or InvalidDataException)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return; // ended locally
            }
        }

        await EndAsync(reason).ConfigureAwait(false);
    }

    private async Task PingLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(PingInterval, cancellationToken).ConfigureAwait(false);
                await SendAsync(new WireMessage { Type = WireMessage.Ping }, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            // The receive loop notices the broken connection and ends the session.
        }
    }

    private async Task EndAsync(SessionEndReason reason)
    {
        if (Interlocked.Exchange(ref _ended, 1) != 0)
        {
            return;
        }

        await _stop.CancelAsync().ConfigureAwait(false);
        await _channel.DisposeAsync().ConfigureAwait(false);
        foreach (var waiting in _pending.Values)
        {
            waiting.TrySetException(new IOException("The session has ended."));
        }

        Ended?.Invoke(this, reason);
    }
}
