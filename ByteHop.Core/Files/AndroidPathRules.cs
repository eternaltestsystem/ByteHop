using System;
using System.Collections.Generic;
using System.Linq;

namespace ByteHop.Core.Files;

/// <summary>
/// Which paths are read-only on Android. Kept free of Android APIs so it can be tested anywhere;
/// <c>AndroidDevice</c> supplies the storage roots.
/// </summary>
public static class AndroidPathRules
{
    private const char Separator = '/';
    private const string AppDataFolder = "Android";

    /// <summary>
    /// True if nothing may be created, overwritten or deleted at <paramref name="normalizedPath"/>:
    /// everything outside the shared storage (system partitions), the storage root itself and its top
    /// level, and the <c>Android</c> folder with everything in it, where apps keep their data. Folders on the
    /// top level such as <c>Download</c> stay usable inside.
    /// </summary>
    public static bool IsProtected(string normalizedPath, IEnumerable<string> storageRoots)
    {
        var path = PathText.TrimEndSeparator(normalizedPath, Separator);
        var root = storageRoots
            .Select(r => PathText.TrimEndSeparator(r, Separator))
            .FirstOrDefault(r => PathText.IsSameOrUnder(path, r, StringComparison.Ordinal, Separator));

        if (root is null)
        {
            return true;
        }

        if (string.Equals(path, root, StringComparison.Ordinal)
            || PathText.IsSameOrUnder(path, root + Separator + AppDataFolder, StringComparison.Ordinal, Separator))
        {
            return true;
        }

        var parent = PathText.Parent(path, Separator);
        return string.Equals(parent, root, StringComparison.Ordinal);
    }

    /// <summary>
    /// True for the folders of other apps in the shared storage, <c>Android/data</c> and <c>Android/obb</c> on
    /// each storage. Older Android versions let an app with access to all files into them; another device
    /// must neither see nor read them, even with the whole storage shared.
    /// </summary>
    public static bool IsAppDataPath(string normalizedPath, IEnumerable<string> storageRoots)
    {
        var path = PathText.TrimEndSeparator(normalizedPath, Separator);
        return storageRoots
            .Select(r => PathText.TrimEndSeparator(r, Separator))
            .Any(root => PathText.IsSameOrUnder(path, $"{root}/{AppDataFolder}/data", StringComparison.Ordinal, Separator)
                         || PathText.IsSameOrUnder(path, $"{root}/{AppDataFolder}/obb", StringComparison.Ordinal, Separator));
    }

    /// <summary>
    /// Turns an app-specific folder such as <c>/storage/1234-5678/Android/data/pkg/files</c> into the
    /// root of its storage volume, <c>/storage/1234-5678</c>.
    /// </summary>
    public static string? StorageRootFromAppFolder(string appFolder)
    {
        var index = appFolder.IndexOf("/Android/data/", StringComparison.Ordinal);
        return index > 0 ? appFolder[..index] : null;
    }
}
