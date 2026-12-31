using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using ByteHop.Core.Connection;
using ByteHop.Core.Sessions;
using Xunit;

namespace ByteHop.Core.Tests.Connection;

/// <summary>Two connection managers on this computer, talking over loopback TCP.</summary>
public class ConnectionManagerTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private static ConnectionManager NewManager(string id, string name, TimeSpan? codeLifetime = null)
    {
        var manager = new ConnectionManager(() => new LocalIdentity(id, name, "machine-" + id, "Linux"))
        {
            CodeLifetime = codeLifetime ?? IncomingRequest.CodeLifetime,
        };
        manager.Start(0);
        return manager;
    }

    private static Peer PeerOf(ConnectionManager manager, string id, string name) =>
        new(id, name, "machine-" + id, IPAddress.Loopback, manager.Port, "Linux");

    private static Task<T> Next<T>(Action<EventHandler<T>> subscribe)
    {
        var source = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        subscribe((_, value) => source.TrySetResult(value));
        return source.Task.WaitAsync(Wait);
    }

    [Fact]
    public async Task The_right_code_starts_an_encrypted_session_on_both_sides()
    {
        await using var pc = NewManager("pc", "BlueFoxRiver");
        await using var phone = NewManager("phone", "RedOwlLake");
        var request = Next<IncomingRequest>(h => phone.RequestReceived += h);
        var phoneSession = Next<Session>(h => phone.SessionStarted += h);

        await using var outgoing = await pc.ConnectAsync(PeerOf(phone, "phone", "RedOwlLake"), ViewMode.Mutual,
            TestContext.Current.CancellationToken);
        var shown = await request;

        Assert.Equal("BlueFoxRiver", shown.Peer.Name);
        Assert.Equal(ViewMode.Mutual, shown.Mode);
        shown.Accept();

        var result = await outgoing.SubmitCodeAsync(shown.Code, TestContext.Current.CancellationToken);

        Assert.Equal(CodeResultKind.Accepted, result.Kind);
        Assert.NotNull(result.Session);
        Assert.True(result.Session.IsInitiator);
        var other = await phoneSession;
        Assert.False(other.IsInitiator);
        Assert.Equal("pc", other.Peer.Id);
        Assert.Same(result.Session, pc.ActiveSession);
        Assert.Same(other, phone.ActiveSession);
    }

    [Fact]
    public async Task The_right_code_alone_starts_no_session_until_the_user_accepts()
    {
        await using var pc = NewManager("pc", "BlueFoxRiver");
        await using var phone = NewManager("phone", "RedOwlLake");
        var request = Next<IncomingRequest>(h => phone.RequestReceived += h);
        var phoneSession = Next<Session>(h => phone.SessionStarted += h);
        await using var outgoing = await pc.ConnectAsync(PeerOf(phone, "phone", "RedOwlLake"), ViewMode.Mutual,
            TestContext.Current.CancellationToken);
        var shown = await request;
        var entered = Next<EventArgs>(h => shown.CodeEntered += (s, e) => h(s, e));

        // Any device can work the code out; what counts is the yes on the phone.
        var submit = outgoing.SubmitCodeAsync(shown.Code, TestContext.Current.CancellationToken);
        await entered;
        await Task.Delay(300, TestContext.Current.CancellationToken);

        Assert.False(submit.IsCompleted);
        Assert.Null(phone.ActiveSession);
        Assert.True(shown.IsCodeEntered);

        shown.Accept();

        Assert.Equal(CodeResultKind.Accepted, (await submit).Kind);
        Assert.Same(await phoneSession, phone.ActiveSession);
    }

    [Fact]
    public async Task Turning_down_after_the_right_code_starts_no_session()
    {
        await using var pc = NewManager("pc", "BlueFoxRiver");
        await using var phone = NewManager("phone", "RedOwlLake");
        var request = Next<IncomingRequest>(h => phone.RequestReceived += h);
        await using var outgoing = await pc.ConnectAsync(PeerOf(phone, "phone", "RedOwlLake"), ViewMode.OnlyMe,
            TestContext.Current.CancellationToken);
        var shown = await request;
        var entered = Next<EventArgs>(h => shown.CodeEntered += (s, e) => h(s, e));
        var finished = Next<IncomingRequestOutcome>(h => shown.Finished += h);

        var submit = outgoing.SubmitCodeAsync(shown.Code, TestContext.Current.CancellationToken);
        await entered;
        shown.Reject();

        var result = await submit;
        Assert.Equal((CodeResultKind.Failed, DenialReason.RejectedByUser), (result.Kind, result.Reason));
        Assert.Equal(IncomingRequestOutcome.Rejected, await finished);
        Assert.Null(phone.ActiveSession);
        Assert.Null(pc.ActiveSession);
    }

    [Fact]
    public async Task A_device_reached_by_its_typed_address_says_who_it_is()
    {
        await using var pc = NewManager("pc", "BlueFoxRiver");
        await using var phone = NewManager("phone", "RedOwlLake");
        var request = Next<IncomingRequest>(h => phone.RequestReceived += h);

        await using var outgoing = await pc.ConnectAsync(Peer.ForAddress(IPAddress.Loopback, phone.Port), ViewMode.OnlyMe,
            TestContext.Current.CancellationToken);

        Assert.Equal("phone", outgoing.Peer.Id);
        Assert.Equal("RedOwlLake", outgoing.Peer.Name);
        Assert.Equal("machine-phone", outgoing.Peer.MachineName);
        Assert.Equal("Linux", outgoing.Peer.Platform);

        var shown = await request;
        shown.Accept();
        var result = await outgoing.SubmitCodeAsync(shown.Code, TestContext.Current.CancellationToken);

        Assert.Equal(CodeResultKind.Accepted, result.Kind);
        Assert.Equal("phone", result.Session!.Peer.Id);
        Assert.Equal("RedOwlLake", result.Session.Peer.Name);
    }

    [Fact]
    public async Task Disconnecting_ends_the_session_on_the_other_side()
    {
        await using var pc = NewManager("pc", "BlueFoxRiver");
        await using var phone = NewManager("phone", "RedOwlLake");
        var request = Next<IncomingRequest>(h => phone.RequestReceived += h);
        var phoneSession = Next<Session>(h => phone.SessionStarted += h);
        var outgoing = await pc.ConnectAsync(PeerOf(phone, "phone", "RedOwlLake"), ViewMode.OnlyMe,
            TestContext.Current.CancellationToken);
        var shown = await request;
        shown.Accept();
        var result = await outgoing.SubmitCodeAsync(shown.Code, TestContext.Current.CancellationToken);
        var other = await phoneSession;
        var ended = Next<SessionEndReason>(h => other.Ended += h);

        await result.Session!.DisconnectAsync();

        Assert.Equal(SessionEndReason.Remote, await ended);
        Assert.Null(phone.ActiveSession);
        Assert.Null(pc.ActiveSession);
    }

    [Fact]
    public async Task Three_wrong_codes_end_the_request_and_lock_out_for_a_while()
    {
        await using var pc = NewManager("pc", "BlueFoxRiver");
        await using var phone = NewManager("phone", "RedOwlLake");
        var request = Next<IncomingRequest>(h => phone.RequestReceived += h);
        var outgoing = await pc.ConnectAsync(PeerOf(phone, "phone", "RedOwlLake"), ViewMode.OnlyMe,
            TestContext.Current.CancellationToken);
        var shown = await request;
        var finished = Next<IncomingRequestOutcome>(h => shown.Finished += h);
        var wrong = shown.Code == "000000" ? "111111" : "000000";

        var first = await outgoing.SubmitCodeAsync(wrong, TestContext.Current.CancellationToken);
        var second = await outgoing.SubmitCodeAsync(wrong, TestContext.Current.CancellationToken);
        var third = await outgoing.SubmitCodeAsync(wrong, TestContext.Current.CancellationToken);

        Assert.Equal((CodeResultKind.Wrong, 2), (first.Kind, first.AttemptsLeft));
        Assert.Equal((CodeResultKind.Wrong, 1), (second.Kind, second.AttemptsLeft));
        Assert.Equal(CodeResultKind.TooManyAttempts, third.Kind);
        Assert.Equal(IncomingRequestOutcome.TooManyWrongCodes, await finished);
        Assert.Null(phone.ActiveSession);

        var denied = await Assert.ThrowsAsync<RequestDeniedException>(() =>
            pc.ConnectAsync(PeerOf(phone, "phone", "RedOwlLake"), ViewMode.OnlyMe, TestContext.Current.CancellationToken));
        Assert.Equal(DenialReason.Locked, denied.Reason);
    }

    [Fact]
    public async Task A_device_in_a_session_turns_away_a_second_request()
    {
        await using var pc = NewManager("pc", "BlueFoxRiver");
        await using var phone = NewManager("phone", "RedOwlLake");
        await using var laptop = NewManager("laptop", "GreenElkHill");
        var request = Next<IncomingRequest>(h => phone.RequestReceived += h);
        var outgoing = await pc.ConnectAsync(PeerOf(phone, "phone", "RedOwlLake"), ViewMode.OnlyMe,
            TestContext.Current.CancellationToken);
        var shown = await request;
        shown.Accept();
        await outgoing.SubmitCodeAsync(shown.Code, TestContext.Current.CancellationToken);

        var denied = await Assert.ThrowsAsync<RequestDeniedException>(() =>
            laptop.ConnectAsync(PeerOf(phone, "phone", "RedOwlLake"), ViewMode.OnlyMe, TestContext.Current.CancellationToken));

        Assert.Equal(DenialReason.Busy, denied.Reason);
    }

    [Fact]
    public async Task A_rejected_request_reaches_the_asking_device()
    {
        await using var pc = NewManager("pc", "BlueFoxRiver");
        await using var phone = NewManager("phone", "RedOwlLake");
        var request = Next<IncomingRequest>(h => phone.RequestReceived += h);
        var outgoing = await pc.ConnectAsync(PeerOf(phone, "phone", "RedOwlLake"), ViewMode.OnlyMe,
            TestContext.Current.CancellationToken);
        var closed = Next<DenialReason>(h => outgoing.Closed += h);

        (await request).Reject();

        Assert.Equal(DenialReason.RejectedByUser, await closed);
        var result = await outgoing.SubmitCodeAsync("123456", TestContext.Current.CancellationToken);
        Assert.Equal(CodeResultKind.Failed, result.Kind);
        Assert.Equal(DenialReason.RejectedByUser, result.Reason);

        // The phone is free again for the next request.
        var again = Next<IncomingRequest>(h => phone.RequestReceived += h);
        await using var second = await pc.ConnectAsync(PeerOf(phone, "phone", "RedOwlLake"), ViewMode.OnlyMe,
            TestContext.Current.CancellationToken);
        await again;
    }

    [Fact]
    public async Task A_code_runs_out()
    {
        await using var pc = NewManager("pc", "BlueFoxRiver");
        await using var phone = NewManager("phone", "RedOwlLake", codeLifetime: TimeSpan.FromMilliseconds(300));
        var request = Next<IncomingRequest>(h => phone.RequestReceived += h);
        var outgoing = await pc.ConnectAsync(PeerOf(phone, "phone", "RedOwlLake"), ViewMode.OnlyMe,
            TestContext.Current.CancellationToken);
        var shown = await request;
        var finished = Next<IncomingRequestOutcome>(h => shown.Finished += h);
        var closed = Next<DenialReason>(h => outgoing.Closed += h);

        Assert.Equal(IncomingRequestOutcome.Expired, await finished);
        Assert.Equal(DenialReason.Expired, await closed);
    }

    [Fact]
    public async Task A_withdrawn_request_ends_on_the_other_side()
    {
        await using var pc = NewManager("pc", "BlueFoxRiver");
        await using var phone = NewManager("phone", "RedOwlLake");
        var request = Next<IncomingRequest>(h => phone.RequestReceived += h);
        var outgoing = await pc.ConnectAsync(PeerOf(phone, "phone", "RedOwlLake"), ViewMode.OnlyMe,
            TestContext.Current.CancellationToken);
        var shown = await request;
        var finished = Next<IncomingRequestOutcome>(h => shown.Finished += h);

        await outgoing.CancelAsync();

        Assert.Equal(IncomingRequestOutcome.Cancelled, await finished);
    }

    [Fact]
    public async Task An_unreachable_device_gives_a_clear_error()
    {
        await using var pc = NewManager("pc", "BlueFoxRiver");
        var closedPort = NewManager("gone", "Gone");
        var port = closedPort.Port;
        await closedPort.DisposeAsync();

        await Assert.ThrowsAsync<System.IO.IOException>(() => pc.ConnectAsync(
            new Peer("gone", "Gone", "", IPAddress.Loopback, port), ViewMode.OnlyMe, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Too_many_requests_from_one_address_are_turned_down_without_asking()
    {
        await using var pc = NewManager("pc", "BlueFoxRiver");
        await using var phone = NewManager("phone", "RedOwlLake");
        var shownCount = 0;
        phone.RequestReceived += (_, _) => Interlocked.Increment(ref shownCount);

        for (var i = 0; i < 6; i++)
        {
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            EventHandler<IncomingRequest> watch = (_, request) => request.Finished += (_, _) => finished.TrySetResult();
            phone.RequestReceived += watch;
            var outgoing = await pc.ConnectAsync(PeerOf(phone, "phone", "RedOwlLake"), ViewMode.OnlyMe,
                TestContext.Current.CancellationToken);
            await outgoing.CancelAsync();
            await finished.Task.WaitAsync(Wait, TestContext.Current.CancellationToken);
            phone.RequestReceived -= watch;
        }

        var denied = await Assert.ThrowsAsync<RequestDeniedException>(() =>
            pc.ConnectAsync(PeerOf(phone, "phone", "RedOwlLake"), ViewMode.OnlyMe, TestContext.Current.CancellationToken));
        Assert.Equal(DenialReason.Locked, denied.Reason);
        Assert.Equal(6, shownCount); // the seventh never showed up
    }

    [Fact]
    public async Task Another_device_answering_at_the_address_of_the_chosen_one_shows_as_itself()
    {
        await using var pc = NewManager("pc", "BlueFoxRiver");
        await using var stranger = NewManager("stranger", "GreyCatHill");

        await using var outgoing = await pc.ConnectAsync(PeerOf(stranger, "papa-pc", "Papa-PC"), ViewMode.OnlyMe,
            TestContext.Current.CancellationToken);

        Assert.Equal("stranger", outgoing.Peer.Id);
        Assert.Equal("GreyCatHill", outgoing.Peer.Name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\u202Eevil")]
    [InlineData("  padded  ")]
    public void Device_ids_that_would_change_when_kept_are_not_accepted(string id)
    {
        Assert.False(ConnectionManager.IsUsableDeviceId(id));
        Assert.True(ConnectionManager.IsUsableDeviceId("a1b2c3d4e5f6"));
    }
}
