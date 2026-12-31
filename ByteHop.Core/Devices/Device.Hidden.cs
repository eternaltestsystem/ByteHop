using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ByteHop.Core.Files;

namespace ByteHop.Core.Devices;

public abstract partial class Device
{
    private IReadOnlyList<FileRef>? _ownDataFolders;

    /// <summary>
    /// The app's own folders: settings with the private device key and the pinned keys of other devices,
    /// log, journal and trash. Another device never sees or touches them, even inside a shared folder.
    /// </summary>
    protected virtual IEnumerable<string> OwnDataFolders => [DataDirectory, Trash.MainDirectory];

    /// <summary>
    /// True if <paramref name="target"/> below the share's <paramref name="root"/> stays out of the other
    /// device's sight and reach: the app's own folders, and anything whose path below the share holds a
    /// name starting with a dot or, on Windows, an item marked hidden or system. Such places hold keys and
    /// settings that run code (<c>~/.ssh</c>, <c>~/.bashrc</c>, <c>~/.config/autostart</c>, <c>AppData</c>),
    /// so a shared home folder would otherwise let a connected device read secrets or plant programs.
    /// Expects both paths from <see cref="NormalizePath"/>, with <paramref name="target"/> inside the share.
    /// </summary>
    public bool IsHiddenFromOthers(FileRef root, FileRef target)
    {
        if (IsOwnData(target))
        {
            return true;
        }

        var relative = Path.GetRelativePath(root.Path, target.Path);
        if (relative == ".")
        {
            return false;
        }

        var current = root.Path;
        foreach (var segment in relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            current = Path.Combine(current, segment);
            if (IsHiddenName(segment) || HasHiddenAttribute(current) || IsHiddenLocation(current))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// <see cref="IsHiddenFromOthers"/> for an entry of <paramref name="folder"/>, which is visible itself;
    /// only a link has to be followed, so listing a large folder stays quick.
    /// </summary>
    public bool IsChildHiddenFromOthers(FileRef root, FileRef folder, string name)
    {
        var child = new FileRef(Path.Combine(folder.Path, name));
        if (IsHiddenName(name) || HasHiddenAttribute(child.Path) || IsHiddenLocation(child.Path) || IsOwnData(child))
        {
            return true;
        }

        try
        {
            if (new FileInfo(child.Path).LinkTarget is null)
            {
                return false;
            }

            var target = NormalizePath(child);
            return !IsSameOrUnder(target, root) || IsHiddenFromOthers(root, target);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>
    /// True for names that systems treat as hidden, such as <c>.ssh</c> or <c>.config</c>, and for files still
    /// being received: another device must neither read a half-arrived file nor overwrite one that waits to be resumed.
    /// </summary>
    public static bool IsHiddenName(string name) => name.StartsWith('.') || LocalFileSystem.IsPartialName(name);

    /// <summary>True if <paramref name="path"/> lies in or contains one of the app's own folders.</summary>
    protected bool IsOwnData(FileRef path) =>
        OwnDataFolderRefs().Any(own => IsSameOrUnder(path, own));

    /// <summary>True if one of the app's own folders lies inside <paramref name="folder"/>.</summary>
    protected bool ContainsOwnData(FileRef folder) =>
        OwnDataFolderRefs().Any(own => IsSameOrUnder(own, folder));

    /// <summary>Whether the system marks the existing item at <paramref name="path"/> as hidden; Windows only.</summary>
    protected virtual bool HasHiddenAttribute(string path) => false;

    /// <summary>
    /// Places of the system kept from other devices whatever they are called, such as the folders of other apps
    /// on Android; a plain check of the path, cheap enough for every item of a folder.
    /// </summary>
    protected virtual bool IsHiddenLocation(string path) => false;

    private IReadOnlyList<FileRef> OwnDataFolderRefs() =>
        _ownDataFolders ??= OwnDataFolders
            .Where(folder => !string.IsNullOrEmpty(folder))
            .Select(folder => NormalizePath(new FileRef(folder)))
            .ToList();
}
