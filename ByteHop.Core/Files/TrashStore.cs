using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using ByteHop.Core.Settings;

namespace ByteHop.Core.Files;

/// <summary>One item in the app's trash.</summary>
/// <param name="DeletedBy">Name of the device that deleted it, if known.</param>
/// <param name="Size">Bytes, for a folder everything inside.</param>
/// <param name="Overwritten">Replaced by an upload rather than deleted.</param>
/// <param name="VolumeRoot">
/// For an item in the trash folder of a drive: the top of that drive when it was deleted, so the item goes back
/// to the same place on the drive even if it now has another letter or mount point.
/// </param>
public sealed record TrashEntry(string Id, string OriginalPath, DateTimeOffset DeletedAt, bool IsDirectory,
    string? DeletedBy = null, long Size = 0, bool Overwritten = false, string? VolumeRoot = null)
{
    public string Name => Path.GetFileName(OriginalPath.TrimEnd('/', '\\'));

    /// <summary>When the item is removed for good.</summary>
    public DateTimeOffset ExpiresAt => DeletedAt + TrashStore.RetentionPeriod;
}

/// <summary>
/// The app's own trash on the device that owns the files. Deleted items stay here for
/// <see cref="RetentionPeriod"/>; this cannot be switched off. Each item lives in its own folder
/// <c>&lt;id&gt;/</c> next to a description <c>&lt;id&gt;.json</c>.
/// </summary>
public sealed class TrashStore
{
    /// <summary>The hidden trash folder at the top of a drive other than the one with the app's data.</summary>
    public const string VolumeFolderName = ".ByteHop-Trash";

    public static readonly TimeSpan RetentionPeriod = TimeSpan.FromDays(30);

    /// <summary>Names the hidden drive trash had in earlier versions; their items are still listed and kept.</summary>
    public static readonly IReadOnlyList<string> FormerVolumeFolderNames = [".FileHop-Trash", ".FileBridge-Trash"];
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly string _directory;
    private readonly TimeProvider _time;
    private readonly Func<IEnumerable<string>>? _volumeRoots;
    private readonly IReadOnlyList<string> _formerDirectories;

    /// <param name="directory">The main trash folder, in the app's data.</param>
    /// <param name="time">Clock; tests pass their own.</param>
    /// <param name="volumeRoots">
    /// The tops of all drives or mount points. With them, an item on another drive goes into a hidden
    /// <see cref="VolumeFolderName"/> at the top of that drive: moving it there is quick, while copying
    /// it to the app's drive takes time and space there. Without them every item goes into
    /// <paramref name="directory"/>.
    /// </param>
    /// <param name="formerDirectories">Trash folders of earlier versions; their items are still listed and kept.</param>
    public TrashStore(string directory, TimeProvider? time = null, Func<IEnumerable<string>>? volumeRoots = null,
        IEnumerable<string>? formerDirectories = null)
    {
        _directory = Path.GetFullPath(directory);
        _time = time ?? TimeProvider.System;
        _volumeRoots = volumeRoots;
        _formerDirectories = (formerDirectories ?? []).Select(Path.GetFullPath)
            .Where(d => !string.Equals(d, _directory, PathComparison)).ToList();
    }

    /// <summary>Raised after an item came in, went back or was removed.</summary>
    public event EventHandler? Changed;

    /// <summary>The main trash folder in the app's data.</summary>
    public string MainDirectory => _directory;

    /// <summary>True for the hidden trash folder of a drive, under its current or a former name.</summary>
    public static bool IsVolumeFolderName(string name) =>
        name.Equals(VolumeFolderName, StringComparison.OrdinalIgnoreCase)
        || FormerVolumeFolderNames.Any(former => former.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Moves a file or folder into the trash.</summary>
    /// <param name="deletedBy">The device that deleted it, shown in the trash.</param>
    /// <param name="overwritten">The device replaced it with an upload.</param>
    public TrashEntry Move(string path, string? deletedBy = null, bool overwritten = false)
    {
        // "C:\share\folder/" on Windows: both separators count, or the name would come out empty.
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (string.IsNullOrEmpty(Path.GetFileName(path)))
        {
            throw new ArgumentException("A drive or root cannot go into the trash.", nameof(path));
        }

        var isDirectory = Directory.Exists(path);
        if (!isDirectory && !File.Exists(path))
        {
            throw new FileNotFoundException("Nothing to delete.", path);
        }

        var place = PlaceFor(path);
        var entry = new TrashEntry(Guid.NewGuid().ToString("N"), path, _time.GetUtcNow(), isDirectory, deletedBy,
            SizeOf(path, isDirectory), overwritten, VolumeRootOf(place));
        var itemFolder = Path.Combine(place, entry.Id);
        Directory.CreateDirectory(itemFolder);
        var destination = Path.Combine(itemFolder, Path.GetFileName(path));

        MoveItem(path, destination, isDirectory);
        File.WriteAllText(DescriptionPath(place, entry.Id),
            JsonSerializer.Serialize(entry, CoreJsonContext.Default.TrashEntry));
        Changed?.Invoke(this, EventArgs.Empty);
        return entry;
    }

    /// <summary>Every item, newest first, from the main folder and the hidden folders on other drives.</summary>
    /// <summary>
    /// Every item, newest first, from the main folder and the hidden folders on other drives. The original path
    /// is where the item goes back (<see cref="Checked"/>).
    /// </summary>
    public IReadOnlyList<TrashEntry> List() =>
        Places()
            .SelectMany(place => Directory.EnumerateFiles(place, "*.json")
                .Select(file => ReadEntry(file) is { } entry ? Checked(place, file, entry) : null))
            .OfType<TrashEntry>()
            .OrderByDescending(entry => entry.DeletedAt)
            .ToList();

    /// <summary>
    /// A description as it may be used, or <c>null</c> for one this app would never have written. The trash folder
    /// of a drive can also hold descriptions written by someone else, for example on a memory card: an item from
    /// there always goes back onto that same drive, at the same place below its top, whatever path the
    /// description names. That also keeps a drive's items usable when the drive gets another letter.
    /// </summary>
    private TrashEntry? Checked(string place, string descriptionFile, TrashEntry entry)
    {
        // Written by hand, a description can also leave out fields the app always fills in.
        if (entry.Id is not { Length: > 0 } id || id.IndexOfAny(['/', '\\', '.']) >= 0
            || !string.Equals(Path.GetFileNameWithoutExtension(descriptionFile), id, StringComparison.Ordinal)
            || entry.OriginalPath is not { Length: > 0 } original || !Path.IsPathFullyQualified(original)
            || string.IsNullOrEmpty(entry.Name))
        {
            return null;
        }

        if (VolumeRootOf(place) is not { } drive)
        {
            return entry; // the app's own folder: only this app writes there
        }

        var path = Path.GetFullPath(original);
        if (IsUnder(path, drive))
        {
            return entry;
        }

        // From another letter or mount point, or claiming another drive: the same place below the top of this one.
        var below = entry.VolumeRoot is { Length: > 0 } formerRoot && Path.IsPathFullyQualified(formerRoot)
                                                              && IsUnder(path, Path.GetFullPath(formerRoot))
            ? Path.GetRelativePath(Path.GetFullPath(formerRoot), path)
            : path[(Path.GetPathRoot(path) ?? string.Empty).Length..];
        var target = Path.GetFullPath(Path.Combine(drive, below));
        return IsUnder(target, drive) && !string.Equals(Path.TrimEndingDirectorySeparator(target),
            Path.TrimEndingDirectorySeparator(drive), PathComparison)
            ? entry with { OriginalPath = target, VolumeRoot = drive }
            : null;
    }

    /// <summary>The top of the drive whose trash folder <paramref name="place"/> is; null for the app's own folder.</summary>
    private static string? VolumeRootOf(string place) =>
        IsVolumeFolderName(Path.GetFileName(place)) ? Path.GetDirectoryName(place) : null;

    /// <summary>
    /// Where an item at <paramref name="path"/> goes: the hidden folder at the top of its drive if that
    /// is another drive than the main folder's and the folder can be created, otherwise the main folder.
    /// </summary>
    public string PlaceFor(string path)
    {
        if (_volumeRoots is null)
        {
            return _directory;
        }

        var roots = VolumeRoots();
        var itemRoot = RootOf(Path.GetFullPath(path), roots);
        if (itemRoot is null || string.Equals(itemRoot, RootOf(_directory, roots), PathComparison))
        {
            return _directory;
        }

        var place = Path.Combine(itemRoot, VolumeFolderName);
        try
        {
            var created = Directory.CreateDirectory(place);
            if (OperatingSystem.IsWindows())
            {
                created.Attributes |= FileAttributes.Hidden; // on Linux the dot hides it
            }

            return place;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return _directory; // a read-only drive or "/" without rights: copy to the main folder instead
        }
    }

    /// <summary>The folders that hold items now.</summary>
    private IEnumerable<string> Places()
    {
        var places = new List<string> { _directory };
        places.AddRange(_formerDirectories);
        if (_volumeRoots is not null)
        {
            places.AddRange(VolumeRoots().SelectMany(root =>
                FormerVolumeFolderNames.Prepend(VolumeFolderName).Select(name => Path.Combine(root, name))));
        }

        return places.Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .Where(Directory.Exists);
    }

    private List<string> VolumeRoots()
    {
        try
        {
            return _volumeRoots!().Select(Path.GetFullPath).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>The deepest drive or mount point that contains <paramref name="path"/>.</summary>
    private static string? RootOf(string path, IEnumerable<string> roots) =>
        roots.Where(root => IsUnder(path, root)).MaxBy(root => root.Length);

    private static bool IsUnder(string path, string root)
    {
        if (root.EndsWith(Path.DirectorySeparatorChar) || root.EndsWith(Path.AltDirectorySeparatorChar))
        {
            return path.StartsWith(root, PathComparison); // "/" or "D:\"
        }

        return string.Equals(path, root, PathComparison)
               || path.StartsWith(root + Path.DirectorySeparatorChar, PathComparison);
    }

    /// <summary>The folder that holds the item <paramref name="id"/>.</summary>
    private string PlaceOf(string id) =>
        Places().FirstOrDefault(place => File.Exists(DescriptionPath(place, id)))
        ?? throw new FileNotFoundException("Unknown trash item.", id);

    /// <summary>
    /// Puts an item back where it was. A missing folder is created again; an existing item with the
    /// same name is not overwritten.
    /// </summary>
    /// <param name="keepBoth">If the name is taken, use a free one such as "report (2).txt" instead of failing.</param>
    /// <returns>Where the item is now.</returns>
    /// <exception cref="IOException">The name is taken and <paramref name="keepBoth"/> is false.</exception>
    public string Restore(string id, bool keepBoth = false)
    {
        var place = PlaceOf(id);
        var description = DescriptionPath(place, id);
        var entry = ReadEntry(description) is { } read && Checked(place, description, read) is { } usable
            ? usable
            : throw new FileNotFoundException("Unknown trash item.", id);
        var source = Path.Combine(place, id, entry.Name);

        var target = entry.OriginalPath;
        if (File.Exists(target) || Directory.Exists(target))
        {
            if (!keepBoth)
            {
                throw new IOException($"'{entry.OriginalPath}' already exists.");
            }

            target = FreeName(target);
        }

        var parent = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        MoveItem(source, target, entry.IsDirectory);
        Forget(id);
        Changed?.Invoke(this, EventArgs.Empty);
        return target;
    }

    /// <summary>Removes an item for good, before its time is up.</summary>
    public void Delete(string id)
    {
        Forget(id);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Empties the trash.</summary>
    public void Clear()
    {
        foreach (var entry in List())
        {
            Forget(entry.Id);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Removes every item older than <see cref="RetentionPeriod"/>.</summary>
    /// <returns>The number of items removed.</returns>
    public int Purge()
    {
        var limit = _time.GetUtcNow() - RetentionPeriod;
        var expired = List().Where(entry => entry.DeletedAt <= limit).ToList();
        foreach (var entry in expired)
        {
            Forget(entry.Id);
        }

        if (expired.Count > 0)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return expired.Count;
    }

    private void Forget(string id)
    {
        if (id.IndexOfAny(['/', '\\', '.']) >= 0)
        {
            throw new ArgumentException("Invalid trash id.", nameof(id));
        }

        var place = Places().FirstOrDefault(p => File.Exists(DescriptionPath(p, id)));
        if (place is null)
        {
            return; // already gone
        }

        var itemFolder = Path.Combine(place, id);
        if (Directory.Exists(itemFolder))
        {
            Directory.Delete(itemFolder, recursive: true);
        }

        File.Delete(DescriptionPath(place, id));
    }

    private static string DescriptionPath(string place, string id)
    {
        if (id.IndexOfAny(['/', '\\', '.']) >= 0)
        {
            throw new ArgumentException("Invalid trash id.", nameof(id));
        }

        return Path.Combine(place, id + ".json");
    }

    private static long SizeOf(string path, bool isDirectory)
    {
        try
        {
            return isDirectory
                ? new DirectoryInfo(path)
                    .EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                    .Sum(f => f.Length)
                : new FileInfo(path).Length;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static string FreeName(string path)
    {
        var folder = Path.GetDirectoryName(path) ?? string.Empty;
        var stem = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        for (var number = 2; ; number++)
        {
            var candidate = Path.Combine(folder, $"{stem} ({number}){extension}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
            {
                return candidate;
            }
        }
    }

    private static TrashEntry? ReadEntry(string descriptionPath)
    {
        try
        {
            return JsonSerializer.Deserialize(File.ReadAllText(descriptionPath), CoreJsonContext.Default.TrashEntry);
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
            return null;
        }
    }

    private static void MoveItem(string source, string destination, bool isDirectory)
    {
        if (!isDirectory)
        {
            File.Move(source, destination); // copies across volumes on its own
            return;
        }

        var sameVolume = string.Equals(Path.GetPathRoot(Path.GetFullPath(source)),
            Path.GetPathRoot(Path.GetFullPath(destination)), StringComparison.OrdinalIgnoreCase);
        if (sameVolume)
        {
            try
            {
                Directory.Move(source, destination);
                return;
            }
            catch (IOException) when (!Directory.Exists(destination))
            {
                // Different mount points on the same root (Linux): fall back to copying.
            }
        }

        CopyDirectory(source, destination);
        Directory.Delete(source, recursive: true);
    }

    /// <summary>Copies a folder; links are copied as links and not followed.</summary>
    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var info in new DirectoryInfo(source).EnumerateFileSystemInfos())
        {
            var target = Path.Combine(destination, info.Name);
            if (info.LinkTarget is { } linkTarget)
            {
                if (info is DirectoryInfo)
                {
                    Directory.CreateSymbolicLink(target, linkTarget);
                }
                else
                {
                    File.CreateSymbolicLink(target, linkTarget);
                }
            }
            else if (info is DirectoryInfo)
            {
                CopyDirectory(info.FullName, target);
            }
            else
            {
                File.Copy(info.FullName, target);
            }
        }
    }
}
