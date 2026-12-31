using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace ByteHop.Core.Activity;

public enum ActivityAction
{
    Connect,
    Disconnect,
    Pull,
    Push,
    Delete,
    DeleteMode,
    WrongCode,
}

public enum ActivityResult
{
    Success,
    Rejected,
    Cancelled,
    Skipped,
    Failed,
}

public enum ActivityDirection
{
    /// <summary>This device did it or asked for it.</summary>
    Outgoing,

    /// <summary>The other device did it here or asked this device.</summary>
    Incoming,
}

/// <summary>A connection, or an attempt that ended without one.</summary>
public sealed record ActivitySession(string Id, DateTimeOffset Start, string PeerId, string PeerName, string PeerMachine,
    string PeerPlatform, string Mode, bool IsInitiator, bool Connected)
{
    public DateTimeOffset? End { get; init; }

    /// <summary>Why it ended, such as "Remote" or "wrong code"; free text.</summary>
    public string? EndReason { get; init; }
}

/// <summary>One action in a session.</summary>
/// <param name="Name">File or folder, relative to the chosen folder; or a short description.</param>
public sealed record ActivityEntry(string SessionId, DateTimeOffset Time, ActivityAction Action, ActivityDirection Direction,
    ActivityResult Result, string? Name = null, long Size = 0, string? Detail = null);

/// <summary>A session with the number of its actions, for the session list.</summary>
public sealed record ActivitySessionSummary(ActivitySession Session, int ActionCount);

/// <summary>What to show; empty fields mean "all".</summary>
public sealed record ActivityFilter
{
    public string? SessionId { get; init; }

    public string? PeerId { get; init; }

    public IReadOnlyCollection<ActivityAction>? Actions { get; init; }

    public IReadOnlyCollection<ActivityResult>? Results { get; init; }

    /// <summary>Part of the file name, as in SQL <c>LIKE '%text%'</c>; <c>%</c> and <c>_</c> work as wildcards.</summary>
    public string? NameContains { get; init; }

    public DateTimeOffset? Since { get; init; }
}

/// <summary>
/// The activity log of this device: every session with its actions, outgoing and incoming. Kept in one
/// JSON line file until the user clears it; each device keeps its own.
/// </summary>
public sealed class ActivityLog
{
    private readonly string _path;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private readonly List<ActivitySession> _sessions = new();
    private readonly List<ActivityEntry> _entries = new();
    private readonly HashSet<string> _running = new(StringComparer.Ordinal);
    private bool _loaded;

    public ActivityLog(string path, TimeProvider? time = null)
    {
        _path = path;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Something was added or removed; raised on the thread that changed it.</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Most requests kept that never became a session (declined, withdrawn, unreachable). They are the only part
    /// of the log a stranger in the network can fill, so a flood of them pushes out only older ones of their kind;
    /// real sessions are never removed except by the user.
    /// </summary>
    internal int MaxAttempts { get; init; } = 1_000;

    public DateTimeOffset Now => _time.GetUtcNow();

    public void StartSession(ActivitySession session)
    {
        lock (_lock)
        {
            Load();
            _sessions.Add(session);
            if (session.Connected)
            {
                _running.Add(session.Id);
            }

            Append(new LogLine { Kind = "session", Session = session });
            TrimIfFull();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void EndSession(string sessionId, string? reason)
    {
        lock (_lock)
        {
            Load();
            _running.Remove(sessionId);
            var index = _sessions.FindIndex(s => s.Id == sessionId);
            if (index < 0)
            {
                return;
            }

            var end = Now;
            _sessions[index] = _sessions[index] with { End = end, EndReason = reason };
            Append(new LogLine { Kind = "end", Id = sessionId, End = end, Reason = reason });
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Add(ActivityEntry entry)
    {
        lock (_lock)
        {
            Load();
            _entries.Add(entry);
            Append(new LogLine { Kind = "entry", Entry = entry });
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>All sessions, newest first, with the number of actions besides connecting and disconnecting.</summary>
    public IReadOnlyList<ActivitySessionSummary> Sessions()
    {
        lock (_lock)
        {
            Load();
            var counts = _entries
                .Where(e => e.Action is not (ActivityAction.Connect or ActivityAction.Disconnect))
                .GroupBy(e => e.SessionId)
                .ToDictionary(g => g.Key, g => g.Count());
            return _sessions
                .OrderByDescending(s => s.Start)
                .Select(s => new ActivitySessionSummary(s, counts.GetValueOrDefault(s.Id)))
                .ToList();
        }
    }

    /// <summary>
    /// The entries that match, one page of them: within one session in the order they happened,
    /// across all sessions newest first.
    /// </summary>
    /// <param name="limit">Page size; <c>null</c> for all.</param>
    public (IReadOnlyList<ActivityEntry> Items, int Total) Query(ActivityFilter filter, int offset = 0, int? limit = null)
    {
        lock (_lock)
        {
            Load();
            var peerSessions = filter.PeerId is null
                ? null
                : _sessions.Where(s => s.PeerId == filter.PeerId).Select(s => s.Id).ToHashSet();
            var name = string.IsNullOrWhiteSpace(filter.NameContains) ? null : LikePattern(filter.NameContains);

            IEnumerable<ActivityEntry> query = _entries.Where(e =>
                (filter.SessionId is null || e.SessionId == filter.SessionId)
                && (peerSessions is null || peerSessions.Contains(e.SessionId))
                && (filter.Actions is null || filter.Actions.Count == 0 || filter.Actions.Contains(e.Action))
                && (filter.Results is null || filter.Results.Count == 0 || filter.Results.Contains(e.Result))
                && (filter.Since is null || e.Time >= filter.Since)
                && (name is null || (e.Name is not null && name.IsMatch(e.Name))));

            var ordered = filter.SessionId is null
                ? query.OrderByDescending(e => e.Time).ToList()
                : query.OrderBy(e => e.Time).ToList();
            var page = ordered.Skip(Math.Max(0, offset));
            return ((limit is { } size ? page.Take(size) : page).ToList(), ordered.Count);
        }
    }

    /// <summary>
    /// True while the session runs in this process. A session without an end because the app was
    /// closed during it does not count: it can be deleted like any other.
    /// </summary>
    public bool IsRunning(string sessionId)
    {
        lock (_lock)
        {
            return _running.Contains(sessionId);
        }
    }

    /// <summary>Removes one session with all its actions. A running session stays.</summary>
    public void DeleteSession(string sessionId)
    {
        lock (_lock)
        {
            Load();
            if (_running.Contains(sessionId))
            {
                return;
            }

            Keep(_sessions, s => s.Id != sessionId);
            Keep(_entries, e => e.SessionId != sessionId);
            Rewrite();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Empties the log, except for a running session, so its further actions keep their place.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            Load();
            Keep(_sessions, s => _running.Contains(s.Id));
            Keep(_entries, e => _running.Contains(e.SessionId));
            Rewrite();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Past <see cref="MaxAttempts"/> requests without a session, removes the oldest of them down to nine tenths,
    /// so the file is rewritten only now and then.
    /// </summary>
    private void TrimIfFull()
    {
        var attempts = _sessions.Where(s => !s.Connected && !_running.Contains(s.Id)).ToList();
        if (attempts.Count <= MaxAttempts)
        {
            return;
        }

        var dropped = attempts.OrderBy(s => s.Start).Take(attempts.Count - MaxAttempts * 9 / 10)
            .Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        Keep(_sessions, s => !dropped.Contains(s.Id));
        Keep(_entries, e => !dropped.Contains(e.SessionId));
        try
        {
            Rewrite();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Tried again with the next request; meanwhile the memory holds the cut log.
        }
    }

    private static void Keep<T>(List<T> items, Func<T, bool> keep)
    {
        var kept = items.Where(keep).ToList();
        items.Clear();
        items.AddRange(kept);
    }

    /// <summary>True if <paramref name="value"/> contains <paramref name="text"/>, as SQL <c>LIKE '%text%'</c>, ignoring case.</summary>
    public static bool Like(string value, string text) => LikePattern(text).IsMatch(value);

    private static Regex LikePattern(string text)
    {
        var pattern = Regex.Escape(text.Trim()).Replace("%", ".*").Replace("_", ".");
        return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    }

    private void Load()
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        if (!File.Exists(_path))
        {
            return;
        }

        foreach (var line in File.ReadLines(_path))
        {
            LogLine? item;
            try
            {
                item = JsonSerializer.Deserialize(line, ActivityJsonContext.Default.LogLine);
            }
            catch (JsonException)
            {
                continue; // a line cut off by a crash; the rest stays readable
            }

            switch (item)
            {
                case { Kind: "session", Session: { } session }:
                    _sessions.Add(session);
                    break;
                case { Kind: "end", Id: { } id }:
                    var index = _sessions.FindIndex(s => s.Id == id);
                    if (index >= 0)
                    {
                        _sessions[index] = _sessions[index] with { End = item.End, EndReason = item.Reason };
                    }

                    break;
                case { Kind: "entry", Entry: { } entry }:
                    _entries.Add(entry);
                    break;
            }
        }
    }

    private void Append(LogLine line)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.AppendAllText(_path, JsonSerializer.Serialize(line, ActivityJsonContext.Default.LogLine) + "\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The log must never stop a transfer; this entry stays in memory only.
        }
    }

    private void Rewrite()
    {
        var lines = _sessions.Select(s => new LogLine { Kind = "session", Session = s })
            .Concat(_entries.Select(e => new LogLine { Kind = "entry", Entry = e }))
            .Select(l => JsonSerializer.Serialize(l, ActivityJsonContext.Default.LogLine));
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporary = _path + ".new";
        File.WriteAllLines(temporary, lines);
        File.Move(temporary, _path, overwrite: true);
    }
}

/// <summary>One line of the log file.</summary>
internal sealed class LogLine
{
    public string Kind { get; set; } = string.Empty;

    public ActivitySession? Session { get; set; }

    public ActivityEntry? Entry { get; set; }

    public string? Id { get; set; }

    public DateTimeOffset? End { get; set; }

    public string? Reason { get; set; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, UseStringEnumConverter = true)]
[JsonSerializable(typeof(LogLine))]
internal sealed partial class ActivityJsonContext : JsonSerializerContext;
