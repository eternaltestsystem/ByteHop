using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ByteHop.Core.Activity;
using ByteHop.Core.Sessions;

namespace ByteHop.Core.Devices;

/// <summary>
/// Writing the activity log: sessions, attempts that ended without one, and every action in both
/// directions. Details are stored as codes (such as "RejectedByUser" or "on:5") and put into words by
/// the user interface.
/// </summary>
public abstract partial class Device
{
    private ActivityLog? _log;

    /// <summary>This device's activity log in its data folder.</summary>
    public ActivityLog Log => _log ??= new ActivityLog(Path.Combine(DataDirectory, "activity.jsonl"), Time);

    /// <summary>Asks the other device to delete items in one of its folders, and logs the outcome.</summary>
    /// <returns>The names that could not be deleted.</returns>
    public async Task<IReadOnlyList<string>> DeleteRemoteAsync(Session session, string shareId, string folder,
        IReadOnlyList<string> names, CancellationToken cancellationToken = default)
    {
        try
        {
            var failed = await session.DeleteAsync(shareId, folder, names, cancellationToken).ConfigureAwait(false);
            foreach (var name in names)
            {
                Record(session, ActivityAction.Delete, ActivityDirection.Outgoing,
                    failed.Contains(name) ? ActivityResult.Failed : ActivityResult.Success, JoinPath(folder, name));
            }

            return failed;
        }
        catch (RequestDeniedException denied)
        {
            Record(session, ActivityAction.Delete, ActivityDirection.Outgoing, ActivityResult.Rejected,
                Summary(folder, names), detail: denied.Reason.ToString());
            throw;
        }
    }

    /// <summary>Asks the other device for its delete mode, and logs the outcome.</summary>
    public async Task<TimeSpan> RequestRemoteDeleteModeAsync(Session session, CancellationToken cancellationToken = default)
    {
        try
        {
            var duration = await session.RequestDeleteModeAsync(cancellationToken).ConfigureAwait(false);
            Record(session, ActivityAction.DeleteMode, ActivityDirection.Outgoing, ActivityResult.Success,
                detail: $"on:{(int)Math.Round(duration.TotalMinutes)}");
            return duration;
        }
        catch (RequestDeniedException denied)
        {
            Record(session, ActivityAction.DeleteMode, ActivityDirection.Outgoing, ActivityResult.Rejected,
                detail: denied.Reason.ToString());
            throw;
        }
    }

    /// <summary>Switches the other device's delete mode off, and logs it.</summary>
    public async Task EndRemoteDeleteModeAsync(Session session, CancellationToken cancellationToken = default)
    {
        Record(session, ActivityAction.DeleteMode, ActivityDirection.Outgoing, ActivityResult.Success, detail: "off");
        await session.EndDeleteModeAsync(cancellationToken).ConfigureAwait(false);
    }

    private void HookActivityLog()
    {
        Connections.SessionStarted += (_, session) =>
        {
            LogSessionStart(session);
            session.Ended += (_, reason) =>
            {
                LogSessionEnd(session, reason);
                OnSessionEnded(session);
            };
        };

        Connections.RequestReceived += (_, request) => request.Finished += (_, outcome) =>
        {
            if (outcome == IncomingRequestOutcome.Accepted)
            {
                return; // logged as a session
            }

            var (result, detail) = outcome switch
            {
                IncomingRequestOutcome.Rejected => (ActivityResult.Rejected, nameof(DenialReason.RejectedByUser)),
                IncomingRequestOutcome.Expired => (ActivityResult.Rejected, nameof(DenialReason.Expired)),
                IncomingRequestOutcome.TooManyWrongCodes => (ActivityResult.Rejected, nameof(DenialReason.Locked)),
                _ => (ActivityResult.Cancelled, "Withdrawn"),
            };
            LogAttempt(request.Peer, request.Mode, isInitiator: false, request.WrongAttempts, result, detail);
        };
    }

    /// <summary>A request to <paramref name="peer"/>; logs it when it ends without a session.</summary>
    private async Task<OutgoingConnection> ConnectLoggedAsync(Peer peer, ViewMode mode, CancellationToken cancellationToken)
    {
        OutgoingConnection connection;
        try
        {
            connection = await Connections.ConnectAsync(peer, mode, cancellationToken).ConfigureAwait(false);
        }
        catch (RequestDeniedException denied)
        {
            LogAttempt(peer, mode, isInitiator: true, 0, ActivityResult.Rejected, denied.Reason.ToString());
            throw;
        }
        catch (IOException)
        {
            LogAttempt(peer, mode, isInitiator: true, 0, ActivityResult.Failed, "Unreachable");
            throw;
        }

        connection.Abandoned += (_, reason) => LogAttempt(peer, mode, isInitiator: true, connection.WrongAttempts,
            reason switch
            {
                null => ActivityResult.Cancelled,
                DenialReason.NoAnswer => ActivityResult.Failed,
                _ => ActivityResult.Rejected,
            },
            reason?.ToString() ?? "Withdrawn");
        return connection;
    }

    private void LogSessionStart(Session session)
    {
        var peer = session.Peer;
        Log.StartSession(new ActivitySession(session.Id, Log.Now, peer.Id, peer.Name, peer.MachineName, peer.Platform,
            session.Mode.ToString(), session.IsInitiator, Connected: true));
        Record(session, ActivityAction.Connect, session.IsInitiator ? ActivityDirection.Outgoing : ActivityDirection.Incoming,
            ActivityResult.Success, detail: session.Mode.ToString());
    }

    private void LogSessionEnd(Session session, SessionEndReason reason)
    {
        Record(session, ActivityAction.Disconnect,
            reason == SessionEndReason.Local ? ActivityDirection.Outgoing : ActivityDirection.Incoming,
            reason == SessionEndReason.Lost ? ActivityResult.Failed : ActivityResult.Success, detail: reason.ToString());
        Log.EndSession(session.Id, reason.ToString());
    }

    /// <summary>An attempt that ended without a session gets its own entry in the session list.</summary>
    private void LogAttempt(Peer peer, ViewMode mode, bool isInitiator, int wrongCodes, ActivityResult result, string detail)
    {
        var id = Guid.NewGuid().ToString("N");
        var direction = isInitiator ? ActivityDirection.Outgoing : ActivityDirection.Incoming;
        Log.StartSession(new ActivitySession(id, Log.Now, peer.Id, peer.Name, peer.MachineName, peer.Platform,
            mode.ToString(), isInitiator, Connected: false));
        for (var i = 1; i <= wrongCodes; i++)
        {
            Log.Add(new ActivityEntry(id, Log.Now, ActivityAction.WrongCode, direction, ActivityResult.Rejected,
                Detail: $"{i}/{OutgoingConnection.MaxAttempts}"));
        }

        Log.Add(new ActivityEntry(id, Log.Now, ActivityAction.Connect, direction, result, Detail: detail));
        Log.EndSession(id, detail);
    }

    private void Record(Session? session, ActivityAction action, ActivityDirection direction, ActivityResult result,
        string? name = null, long size = 0, string? detail = null)
    {
        if (session is null)
        {
            return;
        }

        Log.Add(new ActivityEntry(session.Id, Log.Now, action, direction, result, name, size, detail));
    }

    private static string JoinPath(string? folder, string name) =>
        string.IsNullOrEmpty(folder) ? name : $"{folder.TrimEnd('/')}/{name}";

    /// <summary>"a.jpg, b.jpg, c.jpg +5" for a refused request with many names.</summary>
    private static string Summary(string? folder, IReadOnlyList<string> names)
    {
        var shown = string.Join(", ", names.Take(3).Select(n => JoinPath(folder, n)));
        return names.Count > 3 ? $"{shown} +{names.Count - 3}" : shown;
    }
}
