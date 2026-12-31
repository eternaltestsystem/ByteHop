using System;
using System.IO;
using System.Linq;
using ByteHop.Core.Activity;
using Xunit;

namespace ByteHop.Core.Tests.Activity;

public sealed class ActivityLogTests : IDisposable
{
    private readonly TestFolder _folder = new();
    private readonly ManualTime _time = new();

    private string LogPath => _folder.Combine("activity.jsonl");

    public void Dispose() => _folder.Dispose();

    private ActivityLog NewLog() => new(LogPath, _time);

    private static ActivitySession Session(string id, string peer = "RedOwlLake", string peerId = "phone") =>
        new(id, DateTimeOffset.UnixEpoch, peerId, peer, "Pixel 8", "Android", "Mutual", IsInitiator: true, Connected: true);

    private ActivityEntry Entry(string session, ActivityAction action, string? name = null,
        ActivityResult result = ActivityResult.Success)
    {
        _time.Advance(TimeSpan.FromSeconds(1));
        return new ActivityEntry(session, _time.GetUtcNow(), action, ActivityDirection.Outgoing, result, name);
    }

    /// <summary>Seven entries: s1 with a connect, three pulls, a push and a disconnect; s2 with one delete.</summary>
    private ActivityLog Filled()
    {
        var log = NewLog();
        log.StartSession(Session("s1"));
        log.Add(Entry("s1", ActivityAction.Connect));
        log.Add(Entry("s1", ActivityAction.Pull, "Urlaub/IMG_2041.jpg"));
        log.Add(Entry("s1", ActivityAction.Pull, "Urlaub/IMG_2042.jpg", ActivityResult.Skipped));
        log.Add(Entry("s1", ActivityAction.Pull, "Rechnung_100%.pdf"));
        log.Add(Entry("s1", ActivityAction.Push, "Angebot.pdf", ActivityResult.Rejected));
        log.Add(Entry("s1", ActivityAction.Disconnect));
        log.EndSession("s1", "Local");
        log.StartSession(Session("s2", "GreenElkHill", "laptop"));
        log.Add(Entry("s2", ActivityAction.Delete, "img_2043.JPG"));
        return log;
    }

    [Fact]
    public void Sessions_count_their_actions_without_connecting_and_disconnecting()
    {
        var sessions = Filled().Sessions();

        Assert.Equal(["s1", "s2"], sessions.OrderBy(s => s.Session.Id).Select(s => s.Session.Id));
        Assert.Equal(4, sessions.Single(s => s.Session.Id == "s1").ActionCount);
        Assert.Equal(1, sessions.Single(s => s.Session.Id == "s2").ActionCount);
        Assert.Equal("Local", sessions.Single(s => s.Session.Id == "s1").Session.EndReason);
    }

    [Fact]
    public void Everything_is_still_there_after_a_restart()
    {
        Filled();

        var reopened = NewLog();

        Assert.Equal(2, reopened.Sessions().Count);
        Assert.Equal(7, reopened.Query(new ActivityFilter()).Total);
        Assert.NotNull(reopened.Sessions().Single(s => s.Session.Id == "s1").Session.End);
    }

    [Theory]
    [InlineData("img_204", 3)]          // contains, ignoring case
    [InlineData("Urlaub/", 2)]
    [InlineData("IMG_204_.jpg", 3)]     // _ is one character, case is ignored
    [InlineData("Urlaub%2042", 1)]      // % is anything
    [InlineData("100%", 1)]
    [InlineData("gibt-es-nicht", 0)]
    public void The_name_filter_works_like_sql_like(string text, int expected)
    {
        var (items, total) = Filled().Query(new ActivityFilter { NameContains = text });

        Assert.Equal(expected, total);
        Assert.Equal(expected, items.Count);
    }

    [Fact]
    public void Filters_combine_and_a_session_reads_in_order()
    {
        var log = Filled();

        var pulls = log.Query(new ActivityFilter { SessionId = "s1", Actions = [ActivityAction.Pull] }).Items;
        var successes = log.Query(new ActivityFilter { Results = [ActivityResult.Success], Actions = [ActivityAction.Pull, ActivityAction.Delete] }).Items;
        var laptop = log.Query(new ActivityFilter { PeerId = "laptop" }).Items;

        Assert.Equal(["Urlaub/IMG_2041.jpg", "Urlaub/IMG_2042.jpg", "Rechnung_100%.pdf"], pulls.Select(e => e.Name));
        Assert.Equal(["img_2043.JPG", "Rechnung_100%.pdf", "Urlaub/IMG_2041.jpg"], successes.Select(e => e.Name)); // newest first
        Assert.Equal(ActivityAction.Delete, Assert.Single(laptop).Action);
    }

    [Fact]
    public void Pages_and_all_at_once()
    {
        var log = Filled();

        var first = log.Query(new ActivityFilter(), offset: 0, limit: 3);
        var last = log.Query(new ActivityFilter(), offset: 6, limit: 3);
        var all = log.Query(new ActivityFilter(), offset: 0, limit: null);

        Assert.Equal((3, 7), (first.Items.Count, first.Total));
        Assert.Single(last.Items);
        Assert.Equal(7, all.Items.Count);
        Assert.Equal(all.Items.Take(3), first.Items);
    }

    [Fact]
    public void Time_filter_keeps_recent_entries()
    {
        var log = Filled();
        var since = log.Query(new ActivityFilter { SessionId = "s1" }).Items[3].Time;

        var (_, total) = log.Query(new ActivityFilter { Since = since });

        Assert.Equal(4, total); // push, disconnect, delete and the entry at that time
    }

    [Fact]
    public void Deleting_a_session_and_clearing_last_beyond_a_restart()
    {
        var log = Filled();

        log.DeleteSession("s1");
        Assert.Equal(["s2"], NewLog().Sessions().Select(s => s.Session.Id));
        Assert.Equal(1, NewLog().Query(new ActivityFilter()).Total);

        // s2 is still running in this log: it stays, and cannot be deleted on its own either.
        log.Clear();
        log.DeleteSession("s2");
        Assert.True(log.IsRunning("s2"));
        Assert.Equal(["s2"], NewLog().Sessions().Select(s => s.Session.Id));

        // After a restart nothing runs, so an open session left from a crash can go.
        var restarted = NewLog();
        Assert.False(restarted.IsRunning("s2"));
        restarted.Clear();
        Assert.Empty(NewLog().Sessions());
        Assert.Equal(0, NewLog().Query(new ActivityFilter()).Total);
    }

    [Fact]
    public void A_cut_off_line_does_not_lose_the_rest()
    {
        Filled();
        File.AppendAllText(LogPath, "{\"kind\":\"entry\",\"entry\":{\"sess");

        Assert.Equal(7, NewLog().Query(new ActivityFilter()).Total);
    }

    [Fact]
    public void A_flood_of_requests_never_pushes_real_sessions_out_of_the_log()
    {
        var log = new ActivityLog(LogPath, _time) { MaxAttempts = 20 };
        var real = Session("real") with { Start = _time.GetUtcNow() };
        log.StartSession(real);
        for (var i = 0; i < 300; i++)
        {
            log.Add(Entry("real", ActivityAction.Pull, $"foto{i}.jpg"));
        }

        log.EndSession("real", "Local");
        for (var i = 0; i < 100; i++)
        {
            var attempt = Session($"flood{i}") with { Start = _time.GetUtcNow(), Connected = false };
            log.StartSession(attempt);
            log.Add(Entry(attempt.Id, ActivityAction.Connect, result: ActivityResult.Cancelled));
            log.EndSession(attempt.Id, "Withdrawn");
        }

        Assert.True(log.Sessions().Count(s => !s.Session.Connected) <= 20);
        Assert.Contains(log.Sessions(), s => s.Session.Id == "flood99"); // the newest requests stay
        Assert.Equal(300, log.Query(new ActivityFilter { SessionId = "real" }).Total); // the session stays whole

        var reloaded = NewLog();
        Assert.True(reloaded.Sessions().Count(s => !s.Session.Connected) <= 20); // the file was cut as well
        Assert.Equal(300, reloaded.Query(new ActivityFilter { SessionId = "real" }).Total);
    }
}
