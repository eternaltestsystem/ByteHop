using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using ByteHop.Core.Activity;
using ByteHop.Core.Connection;
using ByteHop.Core.Files;
using ByteHop.Core.Sessions;

namespace ByteHop.Core.Devices;

/// <summary>
/// Requests between two devices in a session: browsing, fetching, uploading, deleting and the delete
/// mode. Everything that touches this device's files is checked here, on the device that owns them.
/// </summary>
public abstract partial class Device
{
    /// <summary>Size of one piece of a file for devices of older versions, which take pieces only inside the JSON.</summary>
    public const int TransferChunkSize = 1024 * 1024;

    /// <summary>Size of one piece for devices that take raw pieces (<see cref="Session.FastPieces"/>).</summary>
    public const int FastChunkSize = 4 * 1024 * 1024;

    /// <summary>
    /// Pieces under way at once with such devices: while one crosses the network, the next is read from disk
    /// and the one before is written there, instead of each waiting for the other.
    /// </summary>
    public const int PiecesInFlight = 4;

    private const string ModeOverwrite = "overwrite";
    private const string ModeKeepBoth = "keep-both";

    /// <summary>Largest image a preview is made of; bigger files keep their symbol.</summary>
    public const long MaxThumbnailSourceBytes = 64L * 1024 * 1024;

    /// <summary>Detail of a log entry: the connection ended in the middle, the transfer can be continued.</summary>
    internal const string Interrupted = "Interrupted";

    /// <summary>
    /// Transfers one device can have open here at once. A transfer is a list of up to 9 MB held in memory;
    /// without a limit, a device could start them until this one runs out.
    /// </summary>
    internal const int MaxOpenTransfers = 32;

    /// <summary>Without an answer, a request that needs the user's consent is refused after this time.</summary>
    public static readonly TimeSpan ApprovalTimeout = TimeSpan.FromSeconds(120);
    private static readonly HashSet<string> ThumbnailExtensions =
        new([".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp"], StringComparer.OrdinalIgnoreCase);

    /// <summary>How long a refusal waits to see whether the other side is just going away.</summary>
    private static readonly TimeSpan EndGrace = TimeSpan.FromSeconds(3);

    /// <summary>How long a piece waits for the one before it, which is under way at the same time.</summary>
    private static readonly TimeSpan PieceWait = TimeSpan.FromSeconds(30);

    /// <summary>Phones are slow: at most two previews are made at the same time.</summary>
    private readonly SemaphoreSlim _thumbnailSlots = new(2, 2);

    private readonly ConcurrentDictionary<string, Ticket> _tickets = new(StringComparer.Ordinal);
    private int _deleteModeVersion;

    /// <summary>
    /// The other device asks for something the user of this device has to allow. Raised on a
    /// background thread; nobody listening means refused.
    /// </summary>
    public event EventHandler<ApprovalRequest>? ApprovalRequested;

    /// <summary>The delete mode of this device was switched on or off. Raised on a background thread.</summary>
    public event EventHandler? DeleteModeChanged;

    /// <summary>Makes previews; set by the user interface. Without it there are none.</summary>
    public IThumbnailMaker? ThumbnailMaker { get; set; }

    /// <summary>Computers show previews of images in the file lists, if switched on; phones never.</summary>
    public bool ShowsThumbnails => this is DesktopDevice && Settings.ShowThumbnails && ThumbnailMaker is not null;

    /// <summary>JPEG, PNG, GIF, BMP and WebP get a preview; HEIC, RAW and videos keep their symbol.</summary>
    public static bool CanHaveThumbnail(string fileName) => ThumbnailExtensions.Contains(Path.GetExtension(fileName));

    /// <summary>A small square preview of an image on this device as PNG, or <c>null</c>.</summary>
    public async Task<byte[]?> MakeThumbnailAsync(FileRef file, int edge, CancellationToken cancellationToken = default)
    {
        if (ThumbnailMaker is not { } maker || !CanHaveThumbnail(file.Path))
        {
            return null;
        }

        await _thumbnailSlots.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var info = new FileInfo(file.Path);
            if (!info.Exists || info.Length > MaxThumbnailSourceBytes)
            {
                return null;
            }

            await using var image = await OpenReadAsync(file).ConfigureAwait(false);
            // A small file can claim a picture of billions of pixels; decoding it would take all memory, and the
            // other device can ask for any image in a share, also one it has just uploaded.
            if (ImageHeader.Read(image) is not { IsSafeToDecode: true })
            {
                return null;
            }

            return await maker.MakeAsync(image, Math.Clamp(edge, 16, 256), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException
                                      or NotSupportedException or ArgumentException)
        {
            return null;
        }
        finally
        {
            _thumbnailSlots.Release();
        }
    }

    /// <summary>
    /// Call after "Hochladen erlauben", "Löschen erlauben" or "Automatischer Modus" changed: the connected
    /// device learns it at once instead of at the next look at the shares. Switching delete off also ends
    /// a running delete mode.
    /// </summary>
    public async Task PublishPermissionsAsync()
    {
        if (!Settings.AllowDelete && DeleteMode.IsActive)
        {
            await EndDeleteModeAsync(ActivityDirection.Outgoing).ConfigureAwait(false);
        }

        if (Connections.ActiveSession is { IsActive: true } session)
        {
            await session.NotifyPermissionsAsync(Settings.AllowPush, Settings.AllowDelete, Settings.ConfirmEach)
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Call after a share was added or removed: a connected device that may see the shares updates its
    /// list at once. Access is checked against the current shares on every request anyway.
    /// </summary>
    public async Task PublishSharesAsync()
    {
        if (Connections.ActiveSession is { IsActive: true, OtherCanSeeMyShares: true } session)
        {
            await session.NotifySharesChangedAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Ends the delete mode of this device early, and tells the other device.</summary>
    public Task EndDeleteModeAsync() => EndDeleteModeAsync(ActivityDirection.Outgoing);

    private async Task EndDeleteModeAsync(ActivityDirection direction)
    {
        if (DeleteMode.IsActive)
        {
            Record(Connections.ActiveSession, ActivityAction.DeleteMode, direction, ActivityResult.Success, detail: "off");
        }

        Interlocked.Increment(ref _deleteModeVersion);
        DeleteMode.Deactivate();
        DeleteModeChanged?.Invoke(this, EventArgs.Empty);
        if (Connections.ActiveSession is { } session)
        {
            await session.NotifyDeleteModeAsync(TimeSpan.Zero).ConfigureAwait(false);
        }
    }

    // ---- This device asks the other one ------------------------------------------------------------

    /// <summary>
    /// Fetches <paramref name="names"/> from a folder of the other device into
    /// <paramref name="localFolder"/>. Folders come with everything inside; links are not followed.
    /// If the connection breaks off, the transfer is kept in <see cref="Journal"/> and can be
    /// continued with <see cref="ResumeAsync"/>.
    /// </summary>
    /// <exception cref="RequestDeniedException">Refused here or by the other device.</exception>
    /// <exception cref="OperationCanceledException">Cancelled, also by the conflict question.</exception>
    public Task<TransferSummary> PullAsync(Session session, string shareId, string remoteFolder,
        IReadOnlyList<string> names, FileRef localFolder, ConflictResolver resolveConflict,
        IProgress<TransferProgress>? progress = null, CancellationToken cancellationToken = default) =>
        PullCoreAsync(session, shareId, remoteFolder, names, localFolder, resolveConflict, progress, null, cancellationToken);

    /// <summary>
    /// Uploads <paramref name="names"/> from <paramref name="localFolder"/> into a folder of the other
    /// device; needs "allow push" there. Folders go with everything inside; links are not followed.
    /// If the connection breaks off, the transfer is kept in <see cref="Journal"/> and can be
    /// continued with <see cref="ResumeAsync"/>.
    /// </summary>
    /// <exception cref="RequestDeniedException">Refused by the other device.</exception>
    /// <exception cref="OperationCanceledException">Cancelled, also by the conflict question.</exception>
    public Task<TransferSummary> PushAsync(Session session, FileRef localFolder, IReadOnlyList<string> names,
        string shareId, string remoteFolder, ConflictResolver resolveConflict,
        IProgress<TransferProgress>? progress = null, CancellationToken cancellationToken = default) =>
        PushCoreAsync(session, localFolder, names, shareId, remoteFolder, resolveConflict, progress, null, cancellationToken);

    /// <summary>
    /// Continues a transfer that broke off when the connection ended. Files already done are not sent
    /// again; a half-written file continues where it stopped, if the source is unchanged. Files that
    /// are gone in the meantime are left out.
    /// </summary>
    /// <exception cref="RequestDeniedException">Refused; the transfer stays pending.</exception>
    public Task<TransferSummary> ResumeAsync(Session session, PendingTransfer pending, ConflictResolver resolveConflict,
        IProgress<TransferProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (pending.PeerId != session.Peer.Id)
        {
            throw new InvalidOperationException("The transfer belongs to another device.");
        }

        IReadOnlyList<string> names = [.. pending.Remaining, .. pending.EmptyFolders];
        if (names.Count == 0)
        {
            Journal.Remove(pending.Id, deletePartial: true);
            return Task.FromResult(new TransferSummary(0, 0));
        }

        return pending.Direction == TransferDirection.Pull
            ? PullCoreAsync(session, pending.ShareId, pending.RemoteFolder, names, new FileRef(pending.LocalFolder),
                resolveConflict, progress, pending, cancellationToken)
            : PushCoreAsync(session, new FileRef(pending.LocalFolder), names, pending.ShareId, pending.RemoteFolder,
                resolveConflict, progress, pending, cancellationToken);
    }

    /// <summary>Forgets a broken-off transfer and deletes its half-written file here.</summary>
    public void DiscardPendingTransfer(PendingTransfer pending) => Journal.Remove(pending.Id, deletePartial: true);

    private async Task<TransferSummary> PullCoreAsync(Session session, string shareId, string remoteFolder,
        IReadOnlyList<string> names, FileRef localFolder, ConflictResolver resolveConflict,
        IProgress<TransferProgress>? progress, PendingTransfer? resume, CancellationToken cancellationToken)
    {
        var folder = NormalizePath(localFolder);
        if (!Directory.Exists(folder.Path))
        {
            throw new RequestDeniedException(DenialReason.NotFound, folder.Path);
        }

        TransferTicketInfo transfer;
        try
        {
            transfer = await session.StartPullAsync(shareId, remoteFolder, names, cancellationToken,
                skipMissing: resume is not null).ConfigureAwait(false);
        }
        catch (RequestDeniedException denied)
        {
            Record(session, ActivityAction.Pull, ActivityDirection.Outgoing, ActivityResult.Rejected,
                Summary(null, names), detail: denied.Reason.ToString());
            throw;
        }

        var files = transfer.Items.Where(i => !i.IsFolder).ToList();
        var job = new PendingJob(Journal, session, TransferDirection.Pull, shareId, remoteFolder, folder.Path,
            transfer.Items.Select(i => (i.Path, i.IsFolder)), resume);
        TransferItem? current = null;
        var total = files.Sum(f => f.Size);
        long done = 0;
        long moved = 0;
        int number = 0, transferred = 0, skipped = 0;
        ConflictDecision? forAll = null;
        string? partial = null;
        var interrupted = false;
        var complete = false;

        KeepAlive(true);
        try
        {
            foreach (var item in transfer.Items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsWithinRequested(item.Path, names))
                {
                    // Only what the user chose may arrive, not files the other device adds on its own.
                    throw new RequestDeniedException(DenialReason.OutsideShare, item.Path);
                }

                var target = TargetIn(folder, item.Path);
                if (IsProtectedPath(target) || IsHiddenFromOthers(folder, target))
                {
                    throw new RequestDeniedException(DenialReason.ProtectedPath, target.Path);
                }

                if (item.IsFolder)
                {
                    Directory.CreateDirectory(target.Path);
                    job.Done(item.Path);
                    continue;
                }

                number++;
                var final = target;
                long startAt = 0;
                if (job.PartialFor(item) is { } earlier && !File.Exists(FinalOf(earlier.PartialPath)))
                {
                    // Broke off in the middle of this file before, and the source is unchanged.
                    final = new FileRef(FinalOf(earlier.PartialPath));
                    startAt = new FileInfo(earlier.PartialPath).Length;
                }
                else if (File.Exists(target.Path) || Directory.Exists(target.Path))
                {
                    var existing = new FileInfo(target.Path);
                    var decision = forAll ?? await resolveConflict(new ConflictInfo(
                        Path.GetFileName(target.Path), ParentOf(item.Path),
                        existing.Exists ? existing.Length : 0, existing.Exists ? existing.LastWriteTimeUtc : DateTimeOffset.MinValue,
                        item.Size, item.Modified)).ConfigureAwait(false)
                        ?? throw new OperationCanceledException("Cancelled at a file that exists already.");
                    if (decision.ApplyToAll)
                    {
                        forAll = decision;
                    }

                    if (decision.Action == ConflictAction.Skip)
                    {
                        skipped++;
                        job.Done(item.Path);
                        Record(session, ActivityAction.Pull, ActivityDirection.Outgoing, ActivityResult.Skipped, item.Path, item.Size);
                        done += item.Size;
                        progress?.Report(new TransferProgress(final.Name, number, files.Count, item.Size, item.Size, done, total, moved));
                        continue;
                    }

                    if (decision.Action == ConflictAction.KeepBoth || Directory.Exists(target.Path))
                    {
                        final = FreeName(target);
                    }
                }

                Directory.CreateDirectory(Path.GetDirectoryName(final.Path)!);
                current = item;
                partial = final.Path + LocalFileSystem.PartialSuffix;
                job.Writing(new PendingFile(item.Path, partial, item.Size, item.Modified));
                using var hash = new FileHash();
                byte[]? expected = null;
                await using (var output = new FileStream(partial, startAt > 0 ? FileMode.Open : FileMode.Create,
                                 FileAccess.ReadWrite, FileShare.None, bufferSize: 81920, useAsync: true))
                {
                    // Continuing: what arrived before counts as well, so the check covers the whole file.
                    await hash.AppendStartAsync(output, startAt, cancellationToken).ConfigureAwait(false);
                    output.Seek(startAt, SeekOrigin.Begin);
                    var offset = startAt;
                    done += startAt;
                    progress?.Report(new TransferProgress(final.Name, number, files.Count, offset, item.Size, done, total, moved));
                    // Several pieces are asked for at once and taken in order of their position.
                    var (pieceSize, depth) = PiecesFor(session);
                    var asked = new Queue<(int Length, Task<FilePiece> Piece)>();
                    var first = offset;
                    var next = offset;
                    try
                    {
                        while (offset < item.Size)
                        {
                            // The first piece opens the file over there and goes alone; the others follow it.
                            while (asked.Count < (offset == first ? 1 : depth) && next < item.Size)
                            {
                                var length = (int)Math.Min(pieceSize, item.Size - next);
                                asked.Enqueue((length, session.ReadAsync(transfer.Ticket, item.Path, next,
                                    session.FastPieces ? pieceSize : null, cancellationToken)));
                                next += length;
                            }

                            var (expectedLength, pending) = asked.Dequeue();
                            var piece = await pending.ConfigureAwait(false);
                            if (piece.Data.Length != expectedLength)
                            {
                                throw new RequestDeniedException(DenialReason.ChangedDuringTransfer, item.Path);
                            }

                            await output.WriteAsync(piece.Data, cancellationToken).ConfigureAwait(false);
                            hash.Append(offset, piece.Data);
                            expected = piece.Hash;
                            offset += piece.Data.Length;
                            done += piece.Data.Length;
                            moved += piece.Data.Length;
                            progress?.Report(new TransferProgress(final.Name, number, files.Count, offset, item.Size, done, total, moved));
                        }
                    }
                    finally
                    {
                        Forget(asked.Select(a => (Task)a.Piece));
                    }

                    if (offset != item.Size)
                    {
                        throw new RequestDeniedException(DenialReason.ChangedDuringTransfer, item.Path);
                    }

                    // An empty file is never read from the other device, so it brings no value to compare.
                    if (item.Size > 0 && (!hash.InOrder || !FileHash.Matches(expected, hash.Finish())))
                    {
                        throw new RequestDeniedException(DenialReason.Corrupted, item.Path);
                    }
                }

                File.Move(partial, final.Path, overwrite: true);
                partial = null;
                current = null;
                transferred++;
                job.Done(item.Path);
                Record(session, ActivityAction.Pull, ActivityDirection.Outgoing, ActivityResult.Success, item.Path, item.Size);
            }

            complete = true;
        }
        catch (Exception e)
        {
            interrupted = await IsInterruptedAsync(session, e).ConfigureAwait(false);
            if (current is not null)
            {
                Record(session, ActivityAction.Pull, ActivityDirection.Outgoing, ResultOf(e), current.Path, current.Size,
                    interrupted ? Interrupted : (e as RequestDeniedException)?.Reason.ToString());
            }

            throw;
        }
        finally
        {
            if (interrupted)
            {
                job.Keep(); // with the half-written file, to continue later
            }
            else
            {
                if (partial is not null)
                {
                    TryDelete(partial);
                }

                job.Forget();
            }

            KeepAlive(false);
            await EndTransferAsync(session, transfer.Ticket, complete, cancellationToken).ConfigureAwait(false);
        }

        return new TransferSummary(transferred, skipped);
    }

    private async Task<TransferSummary> PushCoreAsync(Session session, FileRef localFolder, IReadOnlyList<string> names,
        string shareId, string remoteFolder, ConflictResolver resolveConflict,
        IProgress<TransferProgress>? progress, PendingTransfer? resume, CancellationToken cancellationToken)
    {
        var folder = NormalizePath(localFolder);
        var items = EnumerateItems(folder, folder, names, skipMissing: resume is not null, forOthers: false);
        TransferTicketInfo transfer;
        try
        {
            transfer = await session.StartPushAsync(shareId, remoteFolder,
                items.Select(i => new TransferItem(i.Path, i.IsFolder, i.Size, i.Modified)).ToList(),
                cancellationToken).ConfigureAwait(false);
        }
        catch (RequestDeniedException denied)
        {
            Record(session, ActivityAction.Push, ActivityDirection.Outgoing, ActivityResult.Rejected,
                Summary(null, names), detail: denied.Reason.ToString());
            throw;
        }

        var job = new PendingJob(Journal, session, TransferDirection.Push, shareId, remoteFolder, folder.Path,
            items.Select(i => (i.Path, i.IsFolder)), resume);
        var continueAt = transfer.ContinueAt ?? new Dictionary<string, long>();
        int transferred = 0, skipped = 0;
        LocalItem? current = null;
        var interrupted = false;
        var complete = false;
        KeepAlive(true);
        try
        {
            var existing = transfer.Items.ToDictionary(i => i.Path, StringComparer.Ordinal);
            var send = new List<(LocalItem Item, string? Mode)>();
            ConflictDecision? forAll = null;
            foreach (var item in items)
            {
                if (item.IsFolder || !existing.TryGetValue(item.Path, out var there))
                {
                    send.Add((item, null));
                    continue;
                }

                var decision = forAll ?? await resolveConflict(new ConflictInfo(
                    item.File.Name, ParentOf(item.Path), there.Size, there.Modified, item.Size, item.Modified))
                    .ConfigureAwait(false)
                    ?? throw new OperationCanceledException("Cancelled at a file that exists already.");
                if (decision.ApplyToAll)
                {
                    forAll = decision;
                }

                if (decision.Action == ConflictAction.Skip)
                {
                    skipped++;
                    job.Done(item.Path);
                    Record(session, ActivityAction.Push, ActivityDirection.Outgoing, ActivityResult.Skipped, item.Path, item.Size);
                    continue;
                }

                send.Add((item, decision.Action == ConflictAction.Overwrite ? ModeOverwrite : ModeKeepBoth));
            }

            try
            {
                await session.CommitPushAsync(transfer.Ticket, send.Select(s => (s.Item.Path, s.Mode)).ToList(),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (RequestDeniedException denied)
            {
                Record(session, ActivityAction.Push, ActivityDirection.Outgoing, ActivityResult.Rejected,
                    Summary(null, names), detail: denied.Reason.ToString());
                throw;
            }

            var files = send.Where(s => !s.Item.IsFolder).ToList();
            var total = files.Sum(s => s.Item.Size);
            long done = 0;
            long moved = 0;
            var number = 0;
            var (pieceSize, depth) = PiecesFor(session);
            var buffer = new byte[pieceSize];
            foreach (var (item, _) in send)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (item.IsFolder)
                {
                    await session.WriteAsync(transfer.Ticket, item.Path, 0, [], last: true,
                        cancellationToken: cancellationToken).ConfigureAwait(false);
                    job.Done(item.Path);
                    continue;
                }

                number++;
                current = item;
                await using var input = await OpenReadAsync(item.File).ConfigureAwait(false);
                using var hash = new FileHash();

                // Part of the file arrived before the connection broke off: send only the rest. The part
                // that is there counts for the check as well, so it is read here once.
                var offset = continueAt.TryGetValue(item.Path, out var arrived) && arrived <= item.Size ? arrived : 0;
                if (offset > 0)
                {
                    await hash.AppendStartAsync(input, offset, cancellationToken).ConfigureAwait(false);
                    input.Seek(offset, SeekOrigin.Begin);
                    done += offset;
                }

                progress?.Report(new TransferProgress(item.File.Name, number, files.Count, offset, item.Size, done, total, moved));
                // Several pieces are sent at once; the other device writes them in order of their position.
                var sent = new Queue<(int Length, Task Write)>();
                try
                {
                    var last = false;
                    while (!last || sent.Count > 0)
                    {
                        if (!last && sent.Count < depth)
                        {
                            var at = offset + sent.Sum(s => (long)s.Length);
                            var read = await ReadFullyAsync(input, buffer, cancellationToken).ConfigureAwait(false);
                            last = read < buffer.Length || at + read >= item.Size;
                            hash.Append(at, buffer.AsSpan(0, read));
                            byte[]? value = null;
                            if (last)
                            {
                                EnsureUnchanged(item.File, item.Size, item.Modified, item.Path);
                                value = hash.InOrder && hash.Position == item.Size
                                    ? hash.Finish()
                                    : await FileHash.OfStreamAsync(input, cancellationToken).ConfigureAwait(false);
                            }

                            sent.Enqueue((read, session.WriteAsync(transfer.Ticket, item.Path, at, buffer[..read], last, value,
                                cancellationToken)));
                            continue;
                        }

                        var (length, write) = sent.Dequeue();
                        await write.ConfigureAwait(false);
                        offset += length;
                        done += length;
                        moved += length;
                        progress?.Report(new TransferProgress(item.File.Name, number, files.Count, offset, item.Size, done, total, moved));
                    }
                }
                finally
                {
                    Forget(sent.Select(s => s.Write));
                }

                transferred++;
                current = null;
                job.Done(item.Path);
                Record(session, ActivityAction.Push, ActivityDirection.Outgoing, ActivityResult.Success, item.Path, item.Size);
            }

            complete = true;
        }
        catch (Exception e)
        {
            interrupted = await IsInterruptedAsync(session, e).ConfigureAwait(false);
            if (current is not null)
            {
                Record(session, ActivityAction.Push, ActivityDirection.Outgoing, ResultOf(e), current.Path, current.Size,
                    interrupted ? Interrupted : (e as RequestDeniedException)?.Reason.ToString());
            }

            throw;
        }
        finally
        {
            if (interrupted)
            {
                job.Keep(); // the other device keeps the half-arrived file
            }
            else
            {
                job.Forget();
            }

            KeepAlive(false);
            await EndTransferAsync(session, transfer.Ticket, complete, cancellationToken).ConfigureAwait(false);
        }

        return new TransferSummary(transferred, skipped);
    }

    /// <summary>
    /// True if a transfer broke off because the connection went, so it can be continued: the session
    /// has ended, or a network error came first, since this side may notice the end a moment later.
    /// A refusal for an unknown transfer can be the other side already ending; it waits briefly for
    /// that. Cancelling by the user and every other refusal are no breaking off.
    /// </summary>
    private static async Task<bool> IsInterruptedAsync(Session session, Exception error)
    {
        if (!session.IsActive || error is IOException or ObjectDisposedException)
        {
            return true;
        }

        if (error is not RequestDeniedException { Reason: DenialReason.NotFound })
        {
            return false;
        }

        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<SessionEndReason> onEnded = (_, _) => ended.TrySetResult();
        session.Ended += onEnded;
        try
        {
            if (session.IsActive)
            {
                await Task.WhenAny(ended.Task, Task.Delay(EndGrace)).ConfigureAwait(false);
            }

            return !session.IsActive;
        }
        finally
        {
            session.Ended -= onEnded;
        }
    }

    /// <summary>
    /// Tells the other device the transfer is over. After the user cancelled, the answer is not waited for:
    /// it comes only after the pieces still under way, which can take seconds on a slow network.
    /// </summary>
    private static Task EndTransferAsync(Session session, string ticket, bool complete, CancellationToken cancellationToken)
    {
        var ending = session.EndTransferAsync(ticket, complete);
        return cancellationToken.IsCancellationRequested ? Task.CompletedTask : ending;
    }

    private static string FinalOf(string partialPath) => partialPath[..^LocalFileSystem.PartialSuffix.Length];

    private static ActivityResult ResultOf(Exception e) => e switch
    {
        OperationCanceledException => ActivityResult.Cancelled,
        RequestDeniedException { Reason: DenialReason.Corrupted or DenialReason.ChangedDuringTransfer } => ActivityResult.Failed,
        RequestDeniedException => ActivityResult.Rejected,
        _ => ActivityResult.Failed,
    };

    // ---- The other device asks this one ------------------------------------------------------------

    /// <summary>Answers a request from the other device in a session.</summary>
    private async Task<WireMessage> HandleRequestAsync(Session session, WireMessage request,
        CancellationToken cancellationToken)
    {
        switch (request.Type)
        {
            case WireMessage.TransferEnd:
                await EndServedTicketAsync(session, request.Ticket, request.Complete == true).ConfigureAwait(false);
                return Ok();

            case WireMessage.DeleteModeEnd:
                await EndDeleteModeAsync(ActivityDirection.Incoming).ConfigureAwait(false);
                return Ok();
        }

        if (!session.OtherCanSeeMyShares)
        {
            throw new RequestDeniedException(DenialReason.SharesHidden);
        }

        return request.Type switch
        {
            WireMessage.GetShares => AnswerShares(),
            WireMessage.List => await AnswerListAsync(request).ConfigureAwait(false),
            WireMessage.PullStart => await StartPullHereAsync(session, request, cancellationToken).ConfigureAwait(false),
            WireMessage.Read => await ReadHereAsync(session, request, cancellationToken).ConfigureAwait(false),
            WireMessage.PushStart => StartPushHere(session, request),
            WireMessage.PushCommit => await CommitPushHereAsync(session, request, cancellationToken).ConfigureAwait(false),
            WireMessage.Write => await WriteHereAsync(session, request, cancellationToken).ConfigureAwait(false),
            WireMessage.Delete => await DeleteHereAsync(session, request, cancellationToken).ConfigureAwait(false),
            WireMessage.DeleteModeRequest => await StartDeleteModeHereAsync(session, cancellationToken).ConfigureAwait(false),
            WireMessage.Thumbnail => await ThumbnailHereAsync(request, cancellationToken).ConfigureAwait(false),
            _ => throw new RequestDeniedException(DenialReason.NotFound),
        };
    }

    private static WireMessage Ok() => new() { Type = WireMessage.Result };

    private WireMessage AnswerShares() => new()
    {
        Type = WireMessage.Result,
        AllowPush = Settings.AllowPush,
        AllowDelete = Settings.AllowDelete,
        ConfirmEach = Settings.ConfirmEach,
        Items = GetShares().Select(share => new WireEntry { Id = share.Id, Name = share.Name, Folder = true }).ToList(),
    };

    private async Task<WireMessage> AnswerListAsync(WireMessage request)
    {
        var (share, folder) = FolderOf(request);
        var root = NormalizePath(share.Root);
        var entries = await ListAsync(folder).ConfigureAwait(false);
        return new WireMessage
        {
            Type = WireMessage.Result,
            ReadOnly = IsReadOnlyFolder(folder),
            Items = entries.Where(entry => !IsChildHiddenFromOthers(root, folder, entry.Name))
                .Select(entry => new WireEntry
            {
                Name = entry.Name, Folder = entry.IsDirectory, Size = entry.Size, Modified = entry.LastModified,
            }).ToList(),
        };
    }

    /// <summary>A preview for the other device; no confirmation, also with "confirm each".</summary>
    private async Task<WireMessage> ThumbnailHereAsync(WireMessage request, CancellationToken cancellationToken)
    {
        var share = GetShares().FirstOrDefault(s => s.Id == request.Share)
                    ?? throw new RequestDeniedException(DenialReason.NotFound);
        var file = ResolveInShare(share, request.Path ?? string.Empty);
        var data = await MakeThumbnailAsync(file, request.Edge ?? 72, cancellationToken).ConfigureAwait(false);
        return new WireMessage { Type = WireMessage.Result, Data = data ?? [] };
    }

    private async Task<WireMessage> StartPullHereAsync(Session session, WireMessage request, CancellationToken cancellationToken)
    {
        var (share, folder) = FolderOf(request);
        var items = EnumerateItems(NormalizePath(share.Root), folder, request.Names ?? [],
            skipMissing: request.SkipMissing == true);
        if (Settings.ConfirmEach && !await AskAsync(ApprovalKind.Pull, session, LocationOf(share, request.Path),
                Summarize(items), 0, cancellationToken).ConfigureAwait(false))
        {
            Record(session, ActivityAction.Pull, ActivityDirection.Incoming, ActivityResult.Rejected,
                Summary(request.Path, request.Names ?? []), detail: nameof(DenialReason.RejectedByUser));
            throw new RequestDeniedException(DenialReason.RejectedByUser);
        }

        var ticket = NewTicket(session, isPush: false,
            items.ToDictionary(i => i.Path, i => new TicketItem(i.File, i.IsFolder, i.Size, i.Modified), StringComparer.Ordinal));
        ticket.Approved = true;
        ShowServed(ticket);
        return new WireMessage
        {
            Type = WireMessage.Result,
            Ticket = ticket.Id,
            Items = items.Select(i => new WireEntry { Name = i.Path, Folder = i.IsFolder, Size = i.Size, Modified = i.Modified }).ToList(),
        };
    }

    private async Task<WireMessage> ReadHereAsync(Session session, WireMessage request, CancellationToken cancellationToken)
    {
        var ticket = TicketFor(session, request.Ticket, isPush: false);
        var item = ItemOf(ticket, request.Path);
        await ticket.Lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var offset = request.Offset ?? 0;
            // Several pieces are asked for at once: they are read front to back, so the SHA-256 grows along
            // with them and need not read the whole file again at the end. The first piece of a file comes alone.
            await WaitForTurnAsync(ticket, () => ticket.OpenPath == request.Path
                && ticket.Hash is { InOrder: true } sofar && sofar.Position < offset, cancellationToken).ConfigureAwait(false);
            ThrowIfEnded(ticket);
            if (ticket.OpenPath != request.Path || ticket.Open is null)
            {
                await ticket.CloseAsync().ConfigureAwait(false);
                ticket.Open = await OpenReadAsync(item.Target).ConfigureAwait(false);
                ticket.OpenPath = request.Path;
                ticket.Hash = new FileHash();
                // Continuing in the middle: the part the other device has counts for the check as well.
                await ticket.Hash.AppendStartAsync(ticket.Open, offset, cancellationToken).ConfigureAwait(false);
            }

            ticket.Open.Seek(offset, SeekOrigin.Begin);
            var buffer = new byte[session.FastPieces ? Math.Clamp(request.Length ?? TransferChunkSize, 1, FastChunkSize) : TransferChunkSize];
            var read = await ReadFullyAsync(ticket.Open, buffer, cancellationToken).ConfigureAwait(false);
            ticket.Hash?.Append(offset, buffer.AsSpan(0, read));
            ReportPiece(ticket, request.Path!, offset + read, read);
            byte[]? hash = null;
            if (offset + read >= item.Size || read < buffer.Length)
            {
                EnsureUnchanged(item.Target, item.Size, item.Modified, request.Path!);
                hash = ticket.Hash is { InOrder: true } done && done.Position == item.Size
                    ? done.Finish()
                    : await FileHash.OfStreamAsync(ticket.Open, cancellationToken).ConfigureAwait(false);
                if (!item.Finished)
                {
                    item.Finished = true;
                    item.Succeeded = true;
                    Record(session, ActivityAction.Pull, ActivityDirection.Incoming, ActivityResult.Success, request.Path, item.Size);
                }
            }

            return new WireMessage { Type = WireMessage.Result, Data = buffer[..read], Hash = hash };
        }
        finally
        {
            ticket.SignalAdvanced();
            ticket.Lock.Release();
        }
    }

    private WireMessage StartPushHere(Session session, WireMessage request)
    {
        if (!Settings.AllowPush)
        {
            Record(session, ActivityAction.Push, ActivityDirection.Incoming, ActivityResult.Rejected,
                Summary(request.Path, TopNames(request.Items)), detail: nameof(DenialReason.PushNotAllowed));
            throw new RequestDeniedException(DenialReason.PushNotAllowed);
        }

        var (share, folder) = FolderOf(request);
        var items = new Dictionary<string, TicketItem>(StringComparer.Ordinal);
        var existing = new List<WireEntry>();
        var continueAt = new List<WireEntry>();
        foreach (var entry in request.Items ?? [])
        {
            var target = TargetIn(folder, entry.Name);
            if (!IsSameOrUnder(target, NormalizePath(share.Root)))
            {
                throw new RequestDeniedException(DenialReason.OutsideShare, entry.Name);
            }

            if (IsProtectedPath(target) || IsHiddenFromOthers(NormalizePath(share.Root), target))
            {
                Record(session, ActivityAction.Push, ActivityDirection.Incoming, ActivityResult.Rejected,
                    Summary(request.Path, TopNames(request.Items)), detail: nameof(DenialReason.ProtectedPath));
                throw new RequestDeniedException(DenialReason.ProtectedPath, entry.Name);
            }

            var item = new TicketItem(target, entry.Folder, entry.Size, entry.Modified ?? DateTimeOffset.MinValue);
            items[entry.Name] = item;
            if (entry.Folder)
            {
                continue;
            }

            if (File.Exists(target.Path))
            {
                var file = new FileInfo(target.Path);
                existing.Add(new WireEntry { Name = entry.Name, Size = file.Length, Modified = file.LastWriteTimeUtc });
            }
            else if (Journal.TakeIncoming(session.Peer.Id, target.Path, item.Size, item.Modified) is > 0 and var arrived)
            {
                // The same file from the same device broke off before: it continues where it stopped.
                item.ResumeFrom = arrived;
                continueAt.Add(new WireEntry { Name = entry.Name, Offset = arrived });
            }
        }

        var ticket = NewTicket(session, isPush: true, items);
        ticket.Share = share;
        ticket.RelativeFolder = request.Path ?? string.Empty;
        return new WireMessage { Type = WireMessage.Result, Ticket = ticket.Id, Items = existing, Continue = continueAt };
    }

    private async Task<WireMessage> CommitPushHereAsync(Session session, WireMessage request, CancellationToken cancellationToken)
    {
        var ticket = TicketFor(session, request.Ticket, isPush: true, approved: false);
        var chosen = new Dictionary<string, TicketItem>(StringComparer.Ordinal);
        foreach (var entry in request.Items ?? [])
        {
            var item = ItemOf(ticket, entry.Name);
            item.Mode = entry.Mode is ModeOverwrite or ModeKeepBoth ? entry.Mode : null;
            chosen[entry.Name] = item;
        }

        ticket.Items.Clear();
        foreach (var (path, item) in chosen)
        {
            ticket.Items[path] = item;
        }

        if (Settings.ConfirmEach)
        {
            var summary = Summarize(chosen.Select(c => new LocalItem(c.Key, c.Value.Target, c.Value.IsFolder, c.Value.Size,
                DateTimeOffset.MinValue)).ToList());
            var overwrite = chosen.Values.Count(i => i.Mode == ModeOverwrite);
            if (!await AskAsync(ApprovalKind.Push, session, LocationOf(ticket.Share!, ticket.RelativeFolder), summary,
                    overwrite, cancellationToken).ConfigureAwait(false))
            {
                Record(session, ActivityAction.Push, ActivityDirection.Incoming, ActivityResult.Rejected,
                    Summary(ticket.RelativeFolder, chosen.Keys.Select(k => k.Split('/')[0]).Distinct().ToList()),
                    detail: nameof(DenialReason.RejectedByUser));
                await EndTicketAsync(ticket.Id).ConfigureAwait(false);
                throw new RequestDeniedException(DenialReason.RejectedByUser);
            }
        }

        ticket.Approved = true;
        ShowServed(ticket);
        return Ok();
    }

    private async Task<WireMessage> WriteHereAsync(Session session, WireMessage request, CancellationToken cancellationToken)
    {
        var ticket = TicketFor(session, request.Ticket, isPush: true);
        var item = ItemOf(ticket, request.Path);
        if (item.IsFolder)
        {
            Directory.CreateDirectory(item.Target.Path);
            item.Finished = true;
            item.Succeeded = true;
            return new WireMessage { Type = WireMessage.Result, Path = item.Target.Name };
        }

        var partial = item.Target.Path + LocalFileSystem.PartialSuffix;
        var offset = request.Offset ?? 0;
        await ticket.Lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Each approved file arrives once: writing it again would add copy after copy beyond what was approved.
            if (item.Finished)
            {
                throw new RequestDeniedException(DenialReason.NotFound, request.Path);
            }

            // Several pieces are under way at once and may be taken up out of order: a piece waits for the
            // one before it, so the file is written front to back.
            await WaitForTurnAsync(ticket, () => IsAheadOfTurn(ticket, item, request.Path!, offset, partial), cancellationToken)
                .ConfigureAwait(false);
            ThrowIfEnded(ticket);

            if (offset == 0)
            {
                await ticket.CloseAsync().ConfigureAwait(false);
                Directory.CreateDirectory(Path.GetDirectoryName(partial)!);
                ticket.Open = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                ticket.OpenPath = request.Path;
                ticket.Hash = new FileHash();
            }
            else if (ticket.OpenPath != request.Path && item.ResumeFrom == offset && File.Exists(partial)
                     && new FileInfo(partial).Length == offset)
            {
                // Continuing an upload that broke off: append to what arrived before, which counts for
                // the check as well.
                await ticket.CloseAsync().ConfigureAwait(false);
                ticket.Open = new FileStream(partial, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 81920, useAsync: true);
                ticket.OpenPath = request.Path;
                ticket.Hash = new FileHash();
                await ticket.Hash.AppendStartAsync(ticket.Open, offset, cancellationToken).ConfigureAwait(false);
                ticket.Open.Seek(offset, SeekOrigin.Begin);
                item.ResumeFrom = 0;
            }
            else if (ticket.OpenPath != request.Path || ticket.Open is null || ticket.Open.Position != offset)
            {
                throw new InvalidDataException("Pieces arrived out of order.");
            }

            var data = request.Data ?? [];
            // No more than was announced and approved, and the last piece ends the file exactly.
            if (offset + data.Length > item.Size || (request.Last == true && offset + data.Length != item.Size))
            {
                await ticket.CloseAsync().ConfigureAwait(false);
                TryDelete(partial);
                item.Finished = true;
                Record(session, ActivityAction.Push, ActivityDirection.Incoming, ActivityResult.Failed,
                    request.Path, item.Size, nameof(DenialReason.Corrupted));
                throw new RequestDeniedException(DenialReason.Corrupted, request.Path);
            }

            await ticket.Open.WriteAsync(data, cancellationToken).ConfigureAwait(false);
            ticket.Hash?.Append(offset, data);
            if (request.Last != true)
            {
                ReportPiece(ticket, request.Path!, offset + data.Length, data.Length);
                return Ok();
            }

            var intact = ticket.Hash is { InOrder: true } hash && FileHash.Matches(request.Hash, hash.Finish());
            await ticket.CloseAsync().ConfigureAwait(false);
            if (!intact)
            {
                // Not kept for continuing either: the part that is there may be the broken one.
                TryDelete(partial);
                item.Finished = true;
                Record(session, ActivityAction.Push, ActivityDirection.Incoming, ActivityResult.Failed,
                    request.Path, item.Size, nameof(DenialReason.Corrupted));
                throw new RequestDeniedException(DenialReason.Corrupted, request.Path);
            }
            var final = item.Mode == ModeOverwrite && !Directory.Exists(item.Target.Path) && MoveToTrash(item.Target, session)
                ? item.Target
                : File.Exists(item.Target.Path) || Directory.Exists(item.Target.Path) ? FreeName(item.Target)
                : item.Target;
            File.Move(partial, final.Path);
            item.Finished = true;
            item.Succeeded = true;
            Record(session, ActivityAction.Push, ActivityDirection.Incoming, ActivityResult.Success,
                JoinPath(ParentOf(request.Path!), final.Name), item.Size, item.Mode);
            ReportPiece(ticket, request.Path!, item.Size, data.Length);
            // The device that keeps the files checked every one of them itself: the upload is done.
            if (ticket.Items.Values.All(i => i.Succeeded))
            {
                ReportServed(ticket, ServedTransferState.Completed);
            }
            return new WireMessage { Type = WireMessage.Result, Path = final.Name };
        }
        finally
        {
            ticket.SignalAdvanced();
            ticket.Lock.Release();
        }
    }

    private async Task<WireMessage> DeleteHereAsync(Session session, WireMessage request, CancellationToken cancellationToken)
    {
        var refused = !Settings.AllowDelete ? DenialReason.DeleteNotAllowed
            : !DeleteMode.IsActive ? DenialReason.DeleteModeInactive
            : (DenialReason?)null;
        if (refused is { } reason)
        {
            Record(session, ActivityAction.Delete, ActivityDirection.Incoming, ActivityResult.Rejected,
                Summary(request.Path, request.Names ?? []), detail: reason.ToString());
            throw new RequestDeniedException(reason);
        }

        var (share, folder) = FolderOf(request);
        var targets = (request.Names ?? []).Select(name => (Name: name, File: ChildOf(folder, name))).ToList();
        if (Settings.ConfirmEach)
        {
            var summary = Summarize(EnumerateItems(NormalizePath(share.Root), folder, targets.Select(t => t.Name)));
            if (!await AskAsync(ApprovalKind.Delete, session, LocationOf(share, request.Path), summary, 0, cancellationToken)
                    .ConfigureAwait(false))
            {
                Record(session, ActivityAction.Delete, ActivityDirection.Incoming, ActivityResult.Rejected,
                    Summary(request.Path, request.Names ?? []), detail: nameof(DenialReason.RejectedByUser));
                throw new RequestDeniedException(DenialReason.RejectedByUser);
            }
        }

        var failed = new List<string>();
        foreach (var (name, file) in targets)
        {
            try
            {
                await DeleteAsync(share, file, PeerLabel(session.Peer)).ConfigureAwait(false);
                Record(session, ActivityAction.Delete, ActivityDirection.Incoming, ActivityResult.Success,
                    JoinPath(request.Path, name));
            }
            catch (Exception e) when (e is RequestDeniedException or IOException or UnauthorizedAccessException)
            {
                failed.Add(name);
                Record(session, ActivityAction.Delete, ActivityDirection.Incoming,
                    e is RequestDeniedException ? ActivityResult.Rejected : ActivityResult.Failed,
                    JoinPath(request.Path, name), detail: (e as RequestDeniedException)?.Reason.ToString());
            }
        }

        return new WireMessage { Type = WireMessage.Result, Names = failed };
    }

    private async Task<WireMessage> StartDeleteModeHereAsync(Session session, CancellationToken cancellationToken)
    {
        if (!Settings.AllowDelete)
        {
            Record(session, ActivityAction.DeleteMode, ActivityDirection.Incoming, ActivityResult.Rejected,
                detail: nameof(DenialReason.DeleteNotAllowed));
            throw new RequestDeniedException(DenialReason.DeleteNotAllowed);
        }

        // Switching the delete mode on is always confirmed, also without "confirm each".
        var duration = Settings.DeleteModeDuration;
        if (!await AskAsync(ApprovalKind.DeleteMode, session, string.Empty, [], 0, cancellationToken, duration)
                .ConfigureAwait(false))
        {
            Record(session, ActivityAction.DeleteMode, ActivityDirection.Incoming, ActivityResult.Rejected,
                detail: nameof(DenialReason.RejectedByUser));
            throw new RequestDeniedException(DenialReason.RejectedByUser);
        }

        Record(session, ActivityAction.DeleteMode, ActivityDirection.Incoming, ActivityResult.Success,
            detail: $"on:{(int)Math.Round(duration.TotalMinutes)}");

        var version = Interlocked.Increment(ref _deleteModeVersion);
        DeleteMode.Activate(duration);
        DeleteModeChanged?.Invoke(this, EventArgs.Empty);
        _ = Task.Run(async () =>
        {
            await Task.Delay(duration + TimeSpan.FromMilliseconds(200), CancellationToken.None).ConfigureAwait(false);
            if (Volatile.Read(ref _deleteModeVersion) == version && !DeleteMode.IsActive)
            {
                Record(session, ActivityAction.DeleteMode, ActivityDirection.Outgoing, ActivityResult.Success, detail: "expired");
                DeleteModeChanged?.Invoke(this, EventArgs.Empty);
                await session.NotifyDeleteModeAsync(TimeSpan.Zero).ConfigureAwait(false);
            }
        }, CancellationToken.None);
        return new WireMessage { Type = WireMessage.Result, Seconds = (int)duration.TotalSeconds };
    }

    /// <summary>Tickets and the delete mode belong to a session and end with it.</summary>
    private void OnSessionEnded(Session session)
    {
        foreach (var ticket in _tickets.Values.Where(t => t.Session == session).ToList())
        {
            _ = EndTicketAsync(ticket.Id, connectionLost: true);
        }

        foreach (var cancelled in _cancelledHere.Where(c => c.Value == session).ToList())
        {
            _cancelledHere.TryRemove(cancelled.Key, out _);
        }

        if (DeleteMode.IsActive)
        {
            Interlocked.Increment(ref _deleteModeVersion);
            DeleteMode.Deactivate();
            DeleteModeChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task<bool> AskAsync(ApprovalKind kind, Session session, string location, IReadOnlyList<ApprovalItem> items,
        int overwriteCount, CancellationToken cancellationToken, TimeSpan deleteModeDuration = default)
    {
        var handler = ApprovalRequested;
        if (handler is null)
        {
            return false;
        }

        var request = new ApprovalRequest(kind, session.Peer, location, items, overwriteCount, deleteModeDuration,
            Time.GetUtcNow() + ApprovalTimeout);
        void OnEnded(object? sender, SessionEndReason reason) => request.Complete(false);
        session.Ended += OnEnded;
        try
        {
            if (!session.IsActive)
            {
                return false;
            }

            handler(this, request);
            return await request.WaitAsync(ApprovalTimeout, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            session.Ended -= OnEnded;
        }
    }

    private Ticket NewTicket(Session session, bool isPush, Dictionary<string, TicketItem> items)
    {
        if (_tickets.Values.Count(open => open.Session == session) >= MaxOpenTransfers)
        {
            throw new RequestDeniedException(DenialReason.Busy, "Too many transfers at once.");
        }

        var ticket = new Ticket(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)), session, isPush, items);
        _tickets[ticket.Id] = ticket;
        return ticket;
    }

    private Ticket TicketFor(Session session, string? id, bool isPush, bool approved = true)
    {
        if (id is not null && _cancelledHere.TryGetValue(id, out var owner) && owner == session)
        {
            throw new RequestDeniedException(DenialReason.CancelledByOther);
        }

        if (id is null || !_tickets.TryGetValue(id, out var ticket) || ticket.Session != session
            || ticket.IsPush != isPush || ticket.Approved != approved)
        {
            throw new RequestDeniedException(DenialReason.NotFound, "Unknown transfer.");
        }

        return ticket;
    }

    /// <summary>A piece came for a transfer that ended while it waited for the ticket or its turn.</summary>
    private void ThrowIfEnded(Ticket ticket)
    {
        if (ticket.Ended)
        {
            throw new RequestDeniedException(
                _cancelledHere.ContainsKey(ticket.Id) ? DenialReason.CancelledByOther : DenialReason.NotFound, "Transfer ended.");
        }
    }

    private static TicketItem ItemOf(Ticket ticket, string? path) =>
        path is not null && ticket.Items.TryGetValue(path, out var item)
            ? item
            : throw new RequestDeniedException(DenialReason.OutsideShare, "Not part of this transfer.");

    /// <param name="connectionLost">
    /// The session ended in the middle: half-arrived uploads stay for <see cref="TransferJournal.KeepFor"/>,
    /// so the same device can continue them. Otherwise they are deleted.
    /// </param>
    /// <remarks>
    /// Never waits for the lock by blocking: this also runs while a session ends, partly inside the callbacks
    /// of its cancellation, and a blocked thread there kept a piece from ever releasing the lock.
    /// </remarks>
    private async Task EndTicketAsync(string? id, bool connectionLost = false)
    {
        if (id is null || !_tickets.TryRemove(id, out var ticket))
        {
            return;
        }

        await ticket.Lock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            ticket.Ended = true;
            ticket.SignalAdvanced(); // pieces waiting for their turn give up now
            await ticket.CloseAsync().ConfigureAwait(false);
            if (ticket.IsPush)
            {
                foreach (var (path, item) in ticket.Items.Where(i => !i.Value.IsFolder && !i.Value.Finished))
                {
                    var partial = item.Target.Path + LocalFileSystem.PartialSuffix;
                    var keep = connectionLost && ticket.Approved && File.Exists(partial) && new FileInfo(partial).Length > 0;
                    if (keep)
                    {
                        Journal.AddIncoming(new IncomingPartial(ticket.Session.Peer.Id, item.Target.Path, item.Size,
                            item.Modified, Journal.Now));
                    }
                    else
                    {
                        TryDelete(partial);
                    }

                    if (ticket.Approved)
                    {
                        Record(ticket.Session, ActivityAction.Push, ActivityDirection.Incoming, ActivityResult.Cancelled,
                            JoinPath(ticket.RelativeFolder, path), item.Size, keep ? Interrupted : null);
                    }
                }
            }
        }
        finally
        {
            ticket.Lock.Release();
        }

        ReportServed(ticket, ServedTransferState.Ended);
    }

    /// <summary>The share and folder a request names; the folder must exist.</summary>
    private (Share Share, FileRef Folder) FolderOf(WireMessage request)
    {
        var share = GetShares().FirstOrDefault(s => s.Id == request.Share)
                    ?? throw new RequestDeniedException(DenialReason.NotFound);
        var folder = ResolveInShare(share, request.Path ?? string.Empty);
        if (!Directory.Exists(folder.Path))
        {
            throw new RequestDeniedException(DenialReason.NotFound);
        }

        return (share, folder);
    }

    private static string LocationOf(Share share, string? path) =>
        string.IsNullOrEmpty(path) ? share.Name : $"{share.Name} › {path.Trim('/').Replace("/", " › ")}";

    /// <summary>
    /// A file or folder below <paramref name="folder"/>, given with <c>/</c> between the parts, such as
    /// "Urlaub/Strand/a.jpg" when a transfer is continued. Never leaves the folder.
    /// </summary>
    private FileRef DescendantOf(FileRef folder, string relativePath)
    {
        var parts = relativePath.Split('/');
        var current = folder;
        foreach (var part in parts)
        {
            current = ChildOf(current, part);
        }

        return IsSameOrUnder(current, folder)
            ? current
            : throw new RequestDeniedException(DenialReason.OutsideShare, relativePath);
    }

    /// <summary>A direct child of <paramref name="folder"/>; the name may not contain a path.</summary>
    private FileRef ChildOf(FileRef folder, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.IndexOfAny(['/', '\\']) >= 0)
        {
            throw new RequestDeniedException(DenialReason.OutsideShare, name);
        }

        var child = NormalizePath(new FileRef(Path.Combine(folder.Path, name)));
        return IsSameOrUnder(child, folder) && child.Path != folder.Path
            ? child
            : throw new RequestDeniedException(DenialReason.OutsideShare, name);
    }

    /// <summary>
    /// A path of a transfer (with <c>/</c>) below <paramref name="folder"/>. Characters this system does
    /// not allow in names are replaced; the result never leaves the folder.
    /// </summary>
    private FileRef TargetIn(FileRef folder, string relativePath)
    {
        var segments = relativePath.Split('/');
        if (segments.Any(s => string.IsNullOrWhiteSpace(s) || s is "." or ".."))
        {
            throw new RequestDeniedException(DenialReason.OutsideShare, relativePath);
        }

        var target = NormalizePath(new FileRef(Path.Combine([folder.Path, .. segments.Select(segment => FileNames.ToSafeName(segment, OperatingSystem.IsWindows()))])));
        return IsSameOrUnder(target, folder) && target.Path != folder.Path
            ? target
            : throw new RequestDeniedException(DenialReason.OutsideShare, relativePath);
    }

    /// <summary>
    /// True if an uploaded piece came before the one in front of it: a later piece of the open file, or a piece
    /// of a file whose first piece (or first piece after a break) has not been taken up yet.
    /// </summary>
    private static bool IsAheadOfTurn(Ticket ticket, TicketItem item, string path, long offset, string partial)
    {
        if (offset == 0)
        {
            return false;
        }

        if (ticket.OpenPath == path && ticket.Open is { } open)
        {
            return open.Position < offset;
        }

        var resumesHere = item.ResumeFrom == offset && File.Exists(partial) && new FileInfo(partial).Length == offset;
        return !resumesHere;
    }

    /// <summary>
    /// Waits while <paramref name="isAhead"/> says a piece came before the one in front of it. The ticket's lock is
    /// let go meanwhile, so the earlier piece can be dealt with, and held again afterwards.
    /// </summary>
    /// <exception cref="InvalidDataException">The earlier piece did not come within <see cref="PieceWait"/>.</exception>
    private static async Task WaitForTurnAsync(Ticket ticket, Func<bool> isAhead, CancellationToken cancellationToken)
    {
        while (!ticket.Ended && isAhead())
        {
            var advanced = ticket.Advanced;
            ticket.Lock.Release();
            await Task.WhenAny(advanced, Task.Delay(PieceWait, cancellationToken)).ConfigureAwait(false);
            await ticket.Lock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (!advanced.IsCompleted)
            {
                throw new InvalidDataException("A piece before this one did not arrive.");
            }
        }
    }

    /// <summary>Piece size and pieces under way at once with the device of <paramref name="session"/>.</summary>
    private static (int Size, int Depth) PiecesFor(Session session) =>
        session.FastPieces ? (FastChunkSize, PiecesInFlight) : (TransferChunkSize, 1);

    /// <summary>
    /// Lets go of pieces still under way after a transfer stopped, without waiting for them: pieces behind a
    /// failed one wait for it over there until they give up. Their failures are observed, so none goes unseen.
    /// </summary>
    private static void Forget(IEnumerable<Task> pieces)
    {
        foreach (var piece in pieces)
        {
            _ = piece.ContinueWith(static done => _ = done.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        }
    }

    /// <summary>True if <paramref name="path"/> is one of <paramref name="names"/> or lies inside one of them.</summary>
    internal static bool IsWithinRequested(string path, IEnumerable<string> names) =>
        names.Any(name => path == name || path.StartsWith(name.TrimEnd('/') + "/", StringComparison.Ordinal));

    /// <summary>
    /// Moves a file the other device overwrites into the trash, so it can be restored. False if that failed;
    /// the new file then arrives under a free name and the old one stays.
    /// </summary>
    private bool MoveToTrash(FileRef file, Session session)
    {
        if (!File.Exists(file.Path))
        {
            return true;
        }

        try
        {
            Trash.Move(file.Path, PeerLabel(session.Peer), overwritten: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// The selected names in <paramref name="folder"/> with everything inside folders. Links and junctions
    /// are not followed, and nothing outside <paramref name="root"/> is included.
    /// </summary>
    /// <param name="names">Names in <paramref name="folder"/>; when continuing also deeper paths with <c>/</c>.</param>
    /// <param name="skipMissing">Leave out names that do not exist (any more) instead of refusing.</param>
    /// <param name="forOthers">
    /// For another device: the selected names must not be hidden (<see cref="IsHiddenFromOthers"/>). Hidden
    /// items inside folders are always left out, as the other side would refuse them.
    /// </param>
    private List<LocalItem> EnumerateItems(FileRef root, FileRef folder, IEnumerable<string> names, bool skipMissing = false,
        bool forOthers = true)
    {
        var items = new List<LocalItem>();
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            // Hidden covers names starting with a dot on Linux and Android; skipped folders are not entered.
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System,
        };

        foreach (var name in names)
        {
            var path = DescendantOf(folder, name);
            if (!IsSameOrUnder(path, root))
            {
                throw new RequestDeniedException(DenialReason.OutsideShare, name);
            }

            if (IsInVolumeTrash(name) || (forOthers && IsHiddenFromOthers(root, path)))
            {
                throw new RequestDeniedException(DenialReason.NotFound, name);
            }

            if (skipMissing && !Directory.Exists(path.Path) && !File.Exists(path.Path))
            {
                continue;
            }

            if (Directory.Exists(path.Path))
            {
                var directory = new DirectoryInfo(path.Path);
                items.Add(new LocalItem(name, path, true, 0, directory.LastWriteTimeUtc));
                foreach (var info in directory.EnumerateFileSystemInfos("*", options))
                {
                    if (LocalFileSystem.IsPartialName(info.Name))
                    {
                        continue;
                    }

                    var relative = name + "/" + Path.GetRelativePath(directory.FullName, info.FullName)
                        .Replace(Path.DirectorySeparatorChar, '/');
                    if (IsInVolumeTrash(relative))
                    {
                        continue; // a drive mounted inside the folder brings its hidden trash along
                    }

                    if (relative.Split('/').Any(IsHiddenName) || IsHiddenLocation(info.FullName)
                        || IsOwnData(new FileRef(info.FullName)))
                    {
                        continue;
                    }
                    items.Add(info is FileInfo file
                        ? new LocalItem(relative, new FileRef(file.FullName), false, file.Length, file.LastWriteTimeUtc)
                        : new LocalItem(relative, new FileRef(info.FullName), true, 0, info.LastWriteTimeUtc));
                }
            }
            else if (File.Exists(path.Path))
            {
                var file = new FileInfo(path.Path);
                items.Add(new LocalItem(name, path, false, file.Length, file.LastWriteTimeUtc));
            }
            else
            {
                throw new RequestDeniedException(DenialReason.NotFound, name);
            }
        }

        return items;
    }

    /// <summary>One line per selected name: folders with the number and size of their files.</summary>
    private static IReadOnlyList<ApprovalItem> Summarize(IReadOnlyList<LocalItem> items) =>
        items.GroupBy(i => i.Path.Split('/')[0], StringComparer.Ordinal)
            .Select(group =>
            {
                var top = group.FirstOrDefault(i => i.Path == group.Key);
                var files = group.Where(i => !i.IsFolder).ToList();
                return new ApprovalItem(group.Key, top?.IsFolder ?? true, files.Count, files.Sum(f => f.Size));
            })
            .ToList();

    /// <summary>"IMG_2041 (2).jpg" for "IMG_2041.jpg", with the first number that is free.</summary>
    private static FileRef FreeName(FileRef target)
    {
        var folder = Path.GetDirectoryName(target.Path)!;
        var stem = Path.GetFileNameWithoutExtension(target.Path);
        var extension = Path.GetExtension(target.Path);
        for (var number = 2; ; number++)
        {
            var candidate = Path.Combine(folder, $"{stem} ({number}){extension}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
            {
                return new FileRef(candidate);
            }
        }
    }

    private static string PeerLabel(Peer peer) =>
        string.IsNullOrEmpty(peer.MachineName) ? peer.Name : $"{peer.Name} ({peer.MachineName})";

    /// <summary>The selected names of an upload: the first part of each path.</summary>
    private static IReadOnlyList<string> TopNames(List<WireEntry>? items) =>
        (items ?? []).Select(i => i.Name.Split('/')[0]).Distinct(StringComparer.Ordinal).ToList();

    private static string ParentOf(string relativePath)
    {
        var index = relativePath.LastIndexOf('/');
        return index < 0 ? string.Empty : relativePath[..index];
    }

    /// <summary>
    /// Refuses to finish sending a file whose size or date is no longer what was announced: someone
    /// changed it while it was on its way, so the other device would get a mix of old and new.
    /// </summary>
    /// <exception cref="RequestDeniedException">With <see cref="DenialReason.ChangedDuringTransfer"/>.</exception>
    private static void EnsureUnchanged(FileRef file, long size, DateTimeOffset modified, string path)
    {
        var info = new FileInfo(file.Path);
        if (!info.Exists || info.Length != size || info.LastWriteTimeUtc.Ticks != modified.UtcTicks)
        {
            throw new RequestDeniedException(DenialReason.ChangedDuringTransfer, path);
        }
    }

    private static async Task<int> ReadFullyAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Left over; the next transfer of the same file overwrites it.
        }
    }

    /// <summary>
    /// Keeps track of what is left of a transfer this device started. Written to the journal now and
    /// then, so even a closed app loses little; on a broken connection it stays there, otherwise it goes.
    /// </summary>
    private sealed class PendingJob
    {
        private static readonly TimeSpan SaveInterval = TimeSpan.FromSeconds(2);
        private readonly TransferJournal _journal;
        private readonly List<string> _files;
        private readonly List<string> _emptyFolders;
        private readonly HashSet<string> _done = new(StringComparer.Ordinal);
        private PendingTransfer _pending;
        private DateTimeOffset _savedAt;

        public PendingJob(TransferJournal journal, Session session, TransferDirection direction, string shareId,
            string remoteFolder, string localFolder, IEnumerable<(string Path, bool IsFolder)> items, PendingTransfer? resume)
        {
            _journal = journal;
            var list = items.ToList();
            var parents = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (path, _) in list)
            {
                for (var cut = path.LastIndexOf('/'); cut > 0; cut = path.LastIndexOf('/', cut - 1))
                {
                    parents.Add(path[..cut]);
                }
            }

            _files = list.Where(i => !i.IsFolder).Select(i => i.Path).ToList();
            _emptyFolders = list.Where(i => i.IsFolder && !parents.Contains(i.Path)).Select(i => i.Path).ToList();
            _pending = resume is null
                ? new PendingTransfer(Guid.NewGuid().ToString("N"), session.Peer.Id, session.Peer.Name, direction, shareId,
                    remoteFolder, localFolder, _files, _emptyFolders, _files.Count, journal.Now, journal.Now)
                : resume with { Remaining = _files, EmptyFolders = _emptyFolders };
            _journal.Save(_pending);
            _savedAt = journal.Now;
        }

        /// <summary>The half-written file of this item from before, if its source is unchanged and it still exists.</summary>
        public PendingFile? PartialFor(TransferItem item)
        {
            if (_pending.Partial is not { } partial || partial.Path != item.Path)
            {
                return null;
            }

            if (partial.Size == item.Size && partial.Modified.UtcTicks == item.Modified.UtcTicks
                && File.Exists(partial.PartialPath) && new FileInfo(partial.PartialPath).Length <= item.Size)
            {
                return partial;
            }

            TryDelete(partial.PartialPath); // the source changed: start over
            _pending = _pending with { Partial = null };
            return null;
        }

        public void Writing(PendingFile file)
        {
            _pending = _pending with { Partial = file };
            Save(force: true); // so the half-written file is found again even after a crash
        }

        public void Done(string path)
        {
            _done.Add(path);
            if (_pending.Partial?.Path == path)
            {
                _pending = _pending with { Partial = null };
            }

            Save(force: false);
        }

        /// <summary>The connection broke off: keep what is left for later.</summary>
        public void Keep() => Save(force: true);

        /// <summary>Finished, cancelled or refused: nothing to continue.</summary>
        public void Forget() => _journal.Remove(_pending.Id, deletePartial: false);

        private void Save(bool force)
        {
            if (!force && _journal.Now - _savedAt < SaveInterval)
            {
                return;
            }

            _pending = _pending with
            {
                Remaining = _files.Where(f => !_done.Contains(f)).ToList(),
                EmptyFolders = _emptyFolders.Where(f => !_done.Contains(f)).ToList(),
            };
            _journal.Save(_pending);
            _savedAt = _journal.Now;
        }
    }

    // ---- Helpers ----------------------------------------------------------------------------------

    /// <summary>A file or folder of a transfer on this device.</summary>
    private sealed record LocalItem(string Path, FileRef File, bool IsFolder, long Size, DateTimeOffset Modified);

    private sealed class TicketItem(FileRef target, bool isFolder, long size, DateTimeOffset modified = default)
    {
        public FileRef Target { get; } = target;

        public bool IsFolder { get; } = isFolder;

        public long Size { get; } = size;

        /// <summary>Date of the source file of an upload; with the size it identifies the file when continuing.</summary>
        public DateTimeOffset Modified { get; } = modified;

        /// <summary>Upload continued: the first piece starts here and is appended to the partial file.</summary>
        public long ResumeFrom { get; set; }

        public string? Mode { get; set; }

        public bool Finished { get; set; }

        /// <summary>Arrived and passed the check; <see cref="Finished"/> is also set when it was discarded.</summary>
        public bool Succeeded { get; set; }
    }

    private sealed class Ticket(string id, Session session, bool isPush, Dictionary<string, TicketItem> items)
    {
        private TaskCompletionSource _advanced = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Id { get; } = id;

        public Session Session { get; } = session;

        public bool IsPush { get; } = isPush;

        public Dictionary<string, TicketItem> Items { get; } = items;

        public bool Approved { get; set; }

        /// <summary>Taken out of the list: pieces still under way find nothing to read or write.</summary>
        public bool Ended { get; set; }

        public Share? Share { get; set; }

        public string RelativeFolder { get; set; } = string.Empty;

        /// <summary>What this device shows of the transfer while it runs (<see cref="ServedTransfer"/>).</summary>
        public ServedProgress Progress { get; } = new();

        public SemaphoreSlim Lock { get; } = new(1, 1);

        public Stream? Open { get; set; }

        public string? OpenPath { get; set; }

        /// <summary>SHA-256 of the open file, over the pieces read or written so far.</summary>
        public FileHash? Hash { get; set; }

        /// <summary>Completes when the next piece has been read or written; a fresh one follows each time.</summary>
        public Task Advanced => _advanced.Task;

        public void SignalAdvanced() =>
            Interlocked.Exchange(ref _advanced, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
                .TrySetResult();

        public async Task CloseAsync()
        {
            if (Open is not null)
            {
                await Open.DisposeAsync().ConfigureAwait(false);
            }

            Hash?.Dispose();
            Hash = null;
            Open = null;
            OpenPath = null;
        }
    }
}
