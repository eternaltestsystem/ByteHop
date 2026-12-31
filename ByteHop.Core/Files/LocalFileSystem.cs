using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace ByteHop.Core.Files;

/// <summary>
/// File access through plain paths and System.IO. Used by the desktop devices and by Android, which
/// works with the "all files access" permission and therefore has normal paths as well.
/// </summary>
public static class LocalFileSystem
{
    /// <summary>Suffix of a file that is still being received.</summary>
    public const string PartialSuffix = ".bytehop-part";
    private const int MaxLinkHops = 40;

    /// <summary>Suffixes of unfinished files from earlier versions (FileHop, FileBridge); they stay hidden.</summary>
    private static readonly string[] FormerPartialSuffixes = [".filehop-part", ".filebridge-part"];

    /// <summary>True for a file that is still being received, from this or an earlier version.</summary>
    public static bool IsPartialName(string name) =>
        name.EndsWith(PartialSuffix, StringComparison.Ordinal)
        || FormerPartialSuffixes.Any(suffix => name.EndsWith(suffix, StringComparison.Ordinal));

    public static Task<IReadOnlyList<FileEntry>> ListAsync(string folder)
    {
        var directory = new DirectoryInfo(folder);
        IReadOnlyList<FileEntry> entries = directory
            .EnumerateFileSystemInfos("*", new EnumerationOptions
            {
                IgnoreInaccessible = true,
                AttributesToSkip = 0,
                RecurseSubdirectories = false,
            })
            .Where(info => !IsPartialName(info.Name) && !TrashStore.IsVolumeFolderName(info.Name))
            .Select(info => new FileEntry(
                info.Name,
                info is DirectoryInfo,
                info is FileInfo file ? file.Length : 0,
                info.LastWriteTimeUtc))
            .OrderByDescending(entry => entry.IsDirectory)
            .ThenBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        return Task.FromResult(entries);
    }

    public static Task<Stream> OpenReadAsync(string file) =>
        Task.FromResult<Stream>(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 81920, useAsync: true));

    /// <summary>
    /// Writes <paramref name="data"/> to a partial file next to the target and moves it into place
    /// only when complete, so an aborted transfer never leaves a half-written file under the real name.
    /// </summary>
    public static async Task WriteAsync(string target, Stream data)
    {
        var folder = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
        }

        var partial = target + PartialSuffix;
        await using (var output = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None,
                         bufferSize: 81920, useAsync: true))
        {
            await data.CopyToAsync(output);
        }

        File.Move(partial, target, overwrite: true);
    }

    /// <summary>
    /// Replaces every symbolic link or junction along <paramref name="fullPath"/> by its final target.
    /// Parts that do not exist yet are kept as they are.
    /// </summary>
    public static string ResolveLinks(string fullPath) => ResolveLinks(fullPath, depth: 0);

    private static string ResolveLinks(string fullPath, int depth)
    {
        var root = Path.GetPathRoot(fullPath) ?? string.Empty;
        var rest = fullPath[root.Length..]
            .Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                StringSplitOptions.RemoveEmptyEntries);

        var current = root;
        var hops = 0;
        for (var i = 0; i < rest.Length; i++)
        {
            current = Path.Combine(current, rest[i]);

            FileSystemInfo? info = Directory.Exists(current) ? new DirectoryInfo(current)
                : File.Exists(current) ? new FileInfo(current)
                : null;

            if (info is null)
            {
                // Nothing further exists, so nothing further can be a link.
                return Path.Combine(new[] { current }.Concat(rest.Skip(i + 1)).ToArray());
            }

            if (info.LinkTarget is null)
            {
                continue;
            }

            if (++hops + depth > MaxLinkHops)
            {
                throw new IOException($"Too many symbolic links in '{fullPath}'.");
            }

            var target = info.ResolveLinkTarget(returnFinalTarget: true);
            if (target is not null)
            {
                // The target may itself contain links in its parent folders; resolve it from the start.
                var resolved = ResolveLinks(Path.GetFullPath(target.FullName), depth + hops);
                current = resolved;
            }
        }

        return current;
    }
}
