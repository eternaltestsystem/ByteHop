using System;
using System.Threading;

using System.Threading.Tasks;

namespace ByteHop.Core.Sessions;

public enum IncomingRequestOutcome
{
    Accepted,
    Rejected,
    Expired,
    TooManyWrongCodes,
    Cancelled,
}

/// <summary>
/// Another device wants to connect. The user sees the chosen view mode above <see cref="Code"/>, which
/// has to be entered on the other device, and has to accept the request here as well: the code only
/// shows that no one sits in between, since both devices work it out from what they exchanged, so a
/// modified app could send it without anyone reading it off the screen.
/// </summary>
public sealed class IncomingRequest
{
    /// <summary>How long a code is valid.</summary>
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(2);

    private readonly CancellationTokenSource _reject = new();
    private readonly TaskCompletionSource _accepted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _finished;

    internal IncomingRequest(Peer peer, ViewMode mode, string code, DateTimeOffset expiresAt)
    {
        Peer = peer;
        Mode = mode;
        Code = code;
        ExpiresAt = expiresAt;
    }

    /// <summary>Raised on a background thread after each wrong code.</summary>
    public event EventHandler<int>? WrongCodeEntered;

    /// <summary>Raised once, on a background thread, when the right code was entered on the other device.</summary>
    public event EventHandler? CodeEntered;

    /// <summary>Raised once, on a background thread, when the request is over.</summary>
    public event EventHandler<IncomingRequestOutcome>? Finished;

    public Peer Peer { get; }

    public ViewMode Mode { get; }

    /// <summary>
    /// The other device's public device key, if it proved to hold the private one while pairing;
    /// <c>null</c> if it sent none or a wrong signature.
    /// </summary>
    public byte[]? PeerDeviceKey { get; internal init; }

    /// <summary>The asking device takes pieces as raw bytes; see <see cref="Session.FastPieces"/>.</summary>
    internal bool PeerFastPieces { get; init; }

    /// <summary>Six digits, shown as two groups of three.</summary>
    public string Code { get; }

    public DateTimeOffset ExpiresAt { get; }

    /// <summary>Wrong codes typed on the other device so far.</summary>
    public int WrongAttempts { get; private set; }

    /// <summary>The user here let the device in.</summary>
    public bool IsAccepted => _accepted.Task.IsCompleted;

    /// <summary>The right code was entered on the other device; the session starts once <see cref="Accept"/> was called.</summary>
    public bool IsCodeEntered { get; private set; }

    internal CancellationToken RejectToken => _reject.Token;

    internal Task AcceptedTask => _accepted.Task;

    /// <summary>The user lets the device connect; before or after the code was entered over there.</summary>
    public void Accept() => _accepted.TrySetResult();

    /// <summary>The user declines the request.</summary>
    public void Reject() => _reject.Cancel();

    internal void OnCodeEntered()
    {
        IsCodeEntered = true;
        CodeEntered?.Invoke(this, EventArgs.Empty);
    }

    internal void OnWrongCode(int attempts)
    {
        WrongAttempts = attempts;
        WrongCodeEntered?.Invoke(this, attempts);
    }

    internal void Finish(IncomingRequestOutcome outcome)
    {
        if (Interlocked.Exchange(ref _finished, 1) == 0)
        {
            Finished?.Invoke(this, outcome);
        }
    }
}
