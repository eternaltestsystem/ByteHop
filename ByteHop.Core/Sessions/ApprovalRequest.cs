using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ByteHop.Core.Sessions;

public enum ApprovalKind
{
    /// <summary>The other device wants to fetch files.</summary>
    Pull,

    /// <summary>The other device wants to upload files.</summary>
    Push,

    /// <summary>The other device wants to delete files (in delete mode).</summary>
    Delete,

    /// <summary>The other device wants to switch on the delete mode; always asked.</summary>
    DeleteMode,
}

/// <summary>One selected file or folder in a request; a folder counts its files.</summary>
public sealed record ApprovalItem(string Name, bool IsFolder, int FileCount, long Size);

/// <summary>
/// Something the other device wants to do here and the user of this device has to allow first.
/// Without an answer it is refused after <see cref="Devices.Device.ApprovalTimeout"/>.
/// </summary>
public sealed class ApprovalRequest
{
    private readonly TaskCompletionSource<bool> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal ApprovalRequest(ApprovalKind kind, Peer peer, string location, IReadOnlyList<ApprovalItem> items,
        int overwriteCount, TimeSpan deleteModeDuration, DateTimeOffset expiresAt)
    {
        Kind = kind;
        Peer = peer;
        Location = location;
        Items = items;
        OverwriteCount = overwriteCount;
        DeleteModeDuration = deleteModeDuration;
        ExpiresAt = expiresAt;
    }

    /// <summary>Raised once when the request is over, also when it timed out; the value is the answer.</summary>
    public event EventHandler<bool>? Finished;

    public ApprovalKind Kind { get; }

    public Peer Peer { get; }

    /// <summary>Share and folder, for example "Bilder › Urlaub 2026".</summary>
    public string Location { get; }

    public IReadOnlyList<ApprovalItem> Items { get; }

    /// <summary>For uploads: how many existing files would be replaced.</summary>
    public int OverwriteCount { get; }

    /// <summary>For the delete mode: how long it would last.</summary>
    public TimeSpan DeleteModeDuration { get; }

    public DateTimeOffset ExpiresAt { get; }

    /// <summary>Completes with the answer; false when refused, timed out or the session ended.</summary>
    public Task<bool> Answer => _answer.Task;

    public void Approve() => Complete(true);

    public void Reject() => Complete(false);

    internal void Complete(bool answer)
    {
        if (_answer.TrySetResult(answer))
        {
            Finished?.Invoke(this, answer);
        }
    }

    internal async Task<bool> WaitAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        try
        {
            return await Answer.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException)
        {
            Complete(false);
            return false;
        }
    }
}
