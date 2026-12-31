using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ByteHop.Core.Sessions;

public enum TransferDirection
{
    /// <summary>This device fetches from the other one.</summary>
    Pull,

    /// <summary>This device uploads to the other one.</summary>
    Push,
}

/// <summary>The file of a fetch that was being written when the connection broke off.</summary>
/// <param name="Path">The item's path in the transfer, with <c>/</c>.</param>
/// <param name="PartialPath">The unfinished file on this device; its name ends with <c>.partial</c>.</param>
/// <param name="Size">Size of the source file; it must still match to continue.</param>
/// <param name="Modified">Date of the source file; it must still match to continue.</param>
public sealed record PendingFile(string Path, string PartialPath, long Size, DateTimeOffset Modified);

/// <summary>
/// A transfer this device started and that broke off because the connection ended. With the same
/// device it can be continued later; files already done are not sent again.
/// </summary>
/// <param name="Remaining">Files not yet done, relative to <paramref name="RemoteFolder"/> (pull) or <paramref name="LocalFolder"/> (push).</param>
/// <param name="EmptyFolders">Folders without files that were not created yet.</param>
public sealed record PendingTransfer(
    string Id,
    string PeerId,
    string PeerName,
    TransferDirection Direction,
    string ShareId,
    string RemoteFolder,
    string LocalFolder,
    IReadOnlyList<string> Remaining,
    IReadOnlyList<string> EmptyFolders,
    int TotalFiles,
    DateTimeOffset Started,
    DateTimeOffset Updated)
{
    /// <summary>The half-written file of a fetch, if there is one.</summary>
    public PendingFile? Partial { get; init; }

    public int DoneFiles => TotalFiles - Remaining.Count;
}

/// <summary>
/// An upload from another device that broke off; the unfinished file waits next to its target under
/// <c>&lt;target&gt;.partial</c> until the same device sends the same file again.
/// </summary>
public sealed record IncomingPartial(string PeerId, string Target, long Size, DateTimeOffset Modified, DateTimeOffset Updated);

/// <summary>
/// Remembers broken-off transfers on both sides for <see cref="KeepFor"/>: the ones this device
/// started, to continue them, and unfinished uploads it received, to take them up again. Stored as
/// one JSON file in the app's data folder.
/// </summary>
public sealed class TransferJournal
{
    /// <summary>How long unfinished transfers and their partial files are kept.</summary>
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(7);

    private readonly string _path;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private JournalData? _data;

    public TransferJournal(string path, TimeProvider? time = null)
    {
        _path = path;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Raised when a pending transfer came, changed or went.</summary>
    public event EventHandler? Changed;

    public DateTimeOffset Now => _time.GetUtcNow();

    /// <summary>The broken-off transfers with one device, newest first.</summary>
    public IReadOnlyList<PendingTransfer> PendingWith(string peerId)
    {
        lock (_lock)
        {
            return Load().Pending.Where(p => p.PeerId == peerId).OrderByDescending(p => p.Updated).ToList();
        }
    }

    public PendingTransfer? Find(string id)
    {
        lock (_lock)
        {
            return Load().Pending.FirstOrDefault(p => p.Id == id);
        }
    }

    /// <summary>Adds or replaces a pending transfer.</summary>
    public void Save(PendingTransfer transfer)
    {
        lock (_lock)
        {
            var data = Load();
            data.Pending = [.. data.Pending.Where(p => p.Id != transfer.Id), transfer with { Updated = Now }];
            Write(data);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Forgets a pending transfer; with <paramref name="deletePartial"/> its half-written file goes too.</summary>
    public void Remove(string id, bool deletePartial)
    {
        PendingTransfer? removed;
        lock (_lock)
        {
            var data = Load();
            removed = data.Pending.FirstOrDefault(p => p.Id == id);
            if (removed is null)
            {
                return;
            }

            data.Pending = data.Pending.Where(p => p.Id != id).ToList();
            Write(data);
        }

        if (deletePartial && removed.Partial is { } partial)
        {
            TryDelete(partial.PartialPath);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Remembers an unfinished upload from another device, replacing an older one for the same target.</summary>
    public void AddIncoming(IncomingPartial partial)
    {
        lock (_lock)
        {
            var data = Load();
            data.Incoming = [.. data.Incoming.Where(i => !SamePath(i.Target, partial.Target)), partial with { Updated = Now }];
            Write(data);
        }
    }

    /// <summary>
    /// The length of an unfinished upload of exactly this file from this device, and forgets it; 0 if
    /// there is none. An upload that breaks off again is remembered anew.
    /// </summary>
    public long TakeIncoming(string peerId, string target, long size, DateTimeOffset modified)
    {
        lock (_lock)
        {
            var data = Load();
            var match = data.Incoming.FirstOrDefault(i => SamePath(i.Target, target));
            if (match is null)
            {
                return 0;
            }

            data.Incoming = data.Incoming.Where(i => i != match).ToList();
            Write(data);
            if (match.PeerId != peerId || match.Size != size || match.Modified.UtcTicks != modified.UtcTicks)
            {
                return 0; // another file under the same name: the upload starts over
            }

            try
            {
                var length = new FileInfo(PartialPathOf(target)).Length;
                return length <= size ? length : 0;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return 0;
            }
        }
    }

    /// <summary>Removes everything older than <see cref="KeepFor"/> together with the partial files.</summary>
    /// <returns>The number of entries removed.</returns>
    public int Purge()
    {
        var limit = Now - KeepFor;
        List<PendingTransfer> oldPending;
        List<IncomingPartial> oldIncoming;
        lock (_lock)
        {
            var data = Load();
            oldPending = data.Pending.Where(p => p.Updated <= limit).ToList();
            oldIncoming = data.Incoming.Where(i => i.Updated <= limit).ToList();
            if (oldPending.Count + oldIncoming.Count == 0)
            {
                return 0;
            }

            data.Pending = data.Pending.Except(oldPending).ToList();
            data.Incoming = data.Incoming.Except(oldIncoming).ToList();
            Write(data);
        }

        foreach (var partial in oldPending.Select(p => p.Partial).OfType<PendingFile>())
        {
            TryDelete(partial.PartialPath);
        }

        foreach (var incoming in oldIncoming)
        {
            TryDelete(PartialPathOf(incoming.Target));
        }

        if (oldPending.Count > 0)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return oldPending.Count + oldIncoming.Count;
    }

    public static string PartialPathOf(string target) => target + Files.LocalFileSystem.PartialSuffix;

    private static bool SamePath(string a, string b) =>
        string.Equals(a, b, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private JournalData Load()
    {
        if (_data is not null)
        {
            return _data;
        }

        try
        {
            _data = File.Exists(_path)
                ? JsonSerializer.Deserialize(File.ReadAllText(_path), JournalJsonContext.Default.JournalData)
                : null;
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
            _data = null; // a damaged journal only costs the chance to continue
        }

        return _data ??= new JournalData();
    }

    private void Write(JournalData data)
    {
        _data = data;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        var temporary = _path + ".new";
        File.WriteAllText(temporary, JsonSerializer.Serialize(data, JournalJsonContext.Default.JournalData));
        File.Move(temporary, _path, overwrite: true);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Left for the next clean-up.
        }
    }
}

internal sealed class JournalData
{
    public List<PendingTransfer> Pending { get; set; } = [];

    public List<IncomingPartial> Incoming { get; set; } = [];
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true, WriteIndented = true)]
[JsonSerializable(typeof(JournalData))]
internal sealed partial class JournalJsonContext : JsonSerializerContext;
