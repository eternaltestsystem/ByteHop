using System;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using ByteHop.Core.Connection;

namespace ByteHop.Core.Sessions;

public enum CodeResultKind
{
    /// <summary>The code was right; the session runs.</summary>
    Accepted,

    /// <summary>The code was wrong; another try is possible.</summary>
    Wrong,

    /// <summary>The third wrong code: the request ends, the other device creates a new code.</summary>
    TooManyAttempts,

    /// <summary>The other device rejected the request, the code ran out, or the connection broke.</summary>
    Failed,
}

/// <summary>Outcome of entering a code.</summary>
public sealed record CodeResult(CodeResultKind Kind, Session? Session = null, int AttemptsLeft = 0,
    DenialReason? Reason = null);

/// <summary>
/// A request sent to another device, waiting for the code that device shows. Created by
/// <see cref="Devices.Device.ConnectAsync"/>.
/// </summary>
public sealed class OutgoingConnection : IAsyncDisposable
{
    public const int MaxAttempts = 3;

    /// <summary>After the right code the other device's user still has to accept, as long as the code is valid.</summary>
    internal static readonly TimeSpan AnswerTimeout = IncomingRequest.CodeLifetime + TimeSpan.FromSeconds(10);

    private readonly FrameStream _frames;
    private readonly ECDiffieHellman _key;
    private readonly PairingParticipant _self;
    private readonly PairingParticipant _other;
    private readonly byte[] _transcript;
    private readonly string _expectedCode;
    private readonly Task<WireMessage?> _answer;
    private readonly Action<Session> _onSession;
    private readonly Action _onAbandoned;
    private readonly SessionRequestHandler? _handler;
    private int _attempts;
    private bool _finished;
    private int _abandoned;

    internal OutgoingConnection(FrameStream frames, ECDiffieHellman key, PairingParticipant self,
        PairingParticipant other, Peer peer, ViewMode mode, Action<Session> onSession, Action onAbandoned,
        SessionRequestHandler? handler)
    {
        _handler = handler;
        _frames = frames;
        _key = key;
        _self = self;
        _other = other;
        Peer = peer;
        Mode = mode;
        _onSession = onSession;
        _onAbandoned = onAbandoned;
        _transcript = PairingCrypto.Transcript(self, other, mode.ToString());
        _expectedCode = PairingCrypto.Code(_transcript);

        // The other device may reject or time out while the user is still typing.
        _answer = WireMessage.ReadAsync(frames, CancellationToken.None);
        _answer.ContinueWith(task =>
        {
            _ = task.Exception; // observed: a read cut off by our own cancel is expected
            if (!_finished && (task.IsFaulted || task.Result is null || task.Result.Type == WireMessage.Denied))
            {
                _onAbandoned();
                RaiseAbandoned(ReasonOf(task));
                Closed?.Invoke(this, ReasonOf(task));
            }
        }, TaskScheduler.Default);
    }

    /// <summary>
    /// Raised once when the request ends without a session; <c>null</c> when this side cancelled,
    /// <see cref="DenialReason.Locked"/> after three wrong codes.
    /// </summary>
    public event EventHandler<DenialReason?>? Abandoned;

    /// <summary>Raised if the other device ends the request before the code was accepted.</summary>
    public event EventHandler<DenialReason>? Closed;

    public Peer Peer { get; }

    public ViewMode Mode { get; }

    /// <summary>
    /// The other device's public device key, if it proved to hold the private one while pairing;
    /// <c>null</c> if it sent none or a wrong signature.
    /// </summary>
    public byte[]? PeerDeviceKey { get; internal init; }

    /// <summary>The other device takes pieces as raw bytes; see <see cref="Session.FastPieces"/>.</summary>
    internal bool PeerFastPieces { get; init; }

    public int AttemptsLeft => MaxAttempts - _attempts;

    /// <summary>Wrong codes entered so far.</summary>
    public int WrongAttempts => _attempts;

    public async Task<CodeResult> SubmitCodeAsync(string code, CancellationToken cancellationToken = default)
    {
        if (_finished)
        {
            return new CodeResult(CodeResultKind.Failed, Reason: DenialReason.NoAnswer);
        }

        if (_answer.IsCompleted)
        {
            await FinishAsync(ReasonOf(_answer)).ConfigureAwait(false);
            return new CodeResult(CodeResultKind.Failed, Reason: ReasonOf(_answer));
        }

        try
        {
            if (!PairingCrypto.CodeMatches(code, _expectedCode))
            {
                _attempts++;
                await new WireMessage { Type = WireMessage.WrongCode, Attempt = _attempts }
                    .SendAsync(_frames, cancellationToken).ConfigureAwait(false);
                if (_attempts >= MaxAttempts)
                {
                    await FinishAsync(DenialReason.Locked).ConfigureAwait(false);
                    return new CodeResult(CodeResultKind.TooManyAttempts);
                }

                return new CodeResult(CodeResultKind.Wrong, AttemptsLeft: AttemptsLeft);
            }

            var keys = PairingCrypto.DeriveKeys(_key, _other.PublicKey, _transcript);
            await new WireMessage { Type = WireMessage.Confirm, Mac = PairingCrypto.Confirmation(keys, "initiator", _transcript) }
                .SendAsync(_frames, cancellationToken).ConfigureAwait(false);

            var answer = await _answer.WaitAsync(AnswerTimeout, cancellationToken).ConfigureAwait(false);
            if (answer?.Type != WireMessage.Accepted || answer.Mac is null
                || !PairingCrypto.ConfirmationMatches(keys, "responder", _transcript, answer.Mac))
            {
                var reason = answer?.Type == WireMessage.Denied ? ParseReason(answer.Reason) : DenialReason.NoAnswer;
                await FinishAsync(reason).ConfigureAwait(false);
                return new CodeResult(CodeResultKind.Failed, Reason: reason);
            }

            _finished = true;
            var session = new Session(new SecureChannel(_frames, keys.InitiatorToResponder, keys.ResponderToInitiator),
                Peer, Mode, isInitiator: true, _handler) { PeerDeviceKey = PeerDeviceKey, FastPieces = PeerFastPieces };
            _key.Dispose();
            _onSession(session);
            session.Start();
            return new CodeResult(CodeResultKind.Accepted, session);
        }
        catch (Exception e) when (e is IOException or SocketException or TimeoutException or InvalidDataException
                                      or ObjectDisposedException)
        {
            await FinishAsync(DenialReason.NoAnswer).ConfigureAwait(false);
            return new CodeResult(CodeResultKind.Failed, Reason: DenialReason.NoAnswer);
        }
    }

    /// <summary>Withdraws the request.</summary>
    public async Task CancelAsync() => await FinishAsync().ConfigureAwait(false);

    public async ValueTask DisposeAsync()
    {
        if (!_finished)
        {
            await FinishAsync().ConfigureAwait(false);
        }
    }

    private async Task FinishAsync(DenialReason? reason = null)
    {
        if (_finished)
        {
            return;
        }

        _finished = true;
        _key.Dispose();
        await _frames.DisposeAsync().ConfigureAwait(false);
        _onAbandoned();
        RaiseAbandoned(reason);
    }

    private void RaiseAbandoned(DenialReason? reason)
    {
        if (Interlocked.Exchange(ref _abandoned, 1) == 0)
        {
            Abandoned?.Invoke(this, reason);
        }
    }

    private static DenialReason ReasonOf(Task<WireMessage?> answer) =>
        answer is { IsCompletedSuccessfully: true, Result: { Type: WireMessage.Denied } denied }
            ? ParseReason(denied.Reason)
            : DenialReason.NoAnswer;

    /// <summary>A reason by its name only: numbers or lists of names would give values that do not exist.</summary>
    internal static DenialReason ParseReason(string? reason) =>
        Enum.TryParse<DenialReason>(reason, out var parsed) && Enum.IsDefined(parsed) && parsed.ToString() == reason
            ? parsed
            : DenialReason.NoAnswer;
}
