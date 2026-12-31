using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ByteHop.Core.Sessions;

namespace ByteHop.Core.Devices;

/// <summary>
/// Transfers the other device runs with this one: what this device shows of them while they run, the
/// report when every file arrived, and stopping them from here.
/// </summary>
public abstract partial class Device
{
    /// <summary>Transfers stopped by the user of this device, so the other device learns why its next piece fails.</summary>
    private readonly ConcurrentDictionary<string, Session> _cancelledHere = new(StringComparer.Ordinal);

    /// <summary>
    /// A transfer the other device runs with this one started, moved on or ended. Raised on a background
    /// thread, after each piece; <see cref="ServedTransferState.Completed"/> and
    /// <see cref="ServedTransferState.Ended"/> come once and last.
    /// </summary>
    public event EventHandler<ServedTransfer>? ServedTransferChanged;

    /// <summary>
    /// Stops a transfer the other device runs with this one. A half-arrived upload is deleted, and the other
    /// device is told the user here stopped it (<see cref="DenialReason.CancelledByOther"/>).
    /// </summary>
    public async Task CancelServedTransferAsync(string id)
    {
        if (_tickets.TryGetValue(id, out var ticket))
        {
            _cancelledHere[id] = ticket.Session;
            await EndTicketAsync(id).ConfigureAwait(false);
        }
    }

    /// <summary>The other device ended a transfer; if it says every file arrived, a fetch from here is done.</summary>
    private async Task EndServedTicketAsync(Session session, string? id, bool complete)
    {
        if (id is null)
        {
            return;
        }

        _cancelledHere.TryRemove(id, out _);
        if (complete && _tickets.TryGetValue(id, out var ticket) && ticket.Session == session && !ticket.IsPush
            && ticket.Items.Values.Any(i => !i.IsFolder && i.Succeeded))
        {
            // Files the other device skipped because it has them already were never read: they do not count.
            ReportServed(ticket, ServedTransferState.Completed);
        }

        await EndTicketAsync(id).ConfigureAwait(false);
    }

    /// <summary>From now on the transfer is shown: it was allowed, and files are about to move.</summary>
    private void ShowServed(Ticket ticket)
    {
        if (ticket.Items.Values.Any(i => !i.IsFolder))
        {
            ticket.Progress.Shown = true;
            ReportServed(ticket, ServedTransferState.Running);
        }
    }

    /// <summary>A piece was read or written; <paramref name="fileDone"/> is how far the file is now.</summary>
    private void ReportPiece(Ticket ticket, string path, long fileDone, int length)
    {
        lock (ticket.Progress)
        {
            ticket.Progress.CurrentPath = path;
            ticket.Progress.CurrentDone = fileDone;
            ticket.Progress.Moved += length;
        }

        ReportServed(ticket, ServedTransferState.Running);
    }

    private void ReportServed(Ticket ticket, ServedTransferState state)
    {
        ServedTransfer report;
        lock (ticket.Progress)
        {
            var progress = ticket.Progress;
            if (!progress.Shown || progress.Over)
            {
                return;
            }

            progress.Over = state != ServedTransferState.Running;
            var files = ticket.Items.Where(i => !i.Value.IsFolder).ToList();
            var current = progress.CurrentPath is { } path && ticket.Items.TryGetValue(path, out var item)
                ? (Path: path, Item: item)
                : (Path: files[0].Key, Item: files[0].Value);
            var number = files.FindIndex(f => f.Key == current.Path) + 1;
            report = new ServedTransfer(ticket.Id, ticket.Session.Peer.Name, ticket.IsPush, state,
                Path.GetFileName(current.Path), number, files.Count,
                current.Item.Finished ? current.Item.Size : progress.CurrentPath == current.Path ? progress.CurrentDone : 0,
                current.Item.Size, files.Count(f => f.Value.Succeeded), progress.Moved);
        }

        ServedTransferChanged?.Invoke(this, report);
    }

    /// <summary>What a <see cref="Ticket"/> has shown of itself so far; locked while it changes.</summary>
    private sealed class ServedProgress
    {
        /// <summary>Allowed, with at least one file: the user of this device sees it.</summary>
        public bool Shown { get; set; }

        /// <summary>Completed or ended was reported; nothing comes after that.</summary>
        public bool Over { get; set; }

        public string? CurrentPath { get; set; }

        public long CurrentDone { get; set; }

        public long Moved { get; set; }
    }
}
