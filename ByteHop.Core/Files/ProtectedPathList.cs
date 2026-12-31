using System;
using System.Collections.Generic;
using System.Linq;

namespace ByteHop.Core.Files;

/// <summary>
/// A list of folders in which nothing may be created, overwritten or deleted. Works on normalized
/// path strings only, so the rules of every platform can be tested on any platform.
/// </summary>
public sealed class ProtectedPathList
{
    private readonly string[] _roots;
    private readonly StringComparison _comparison;
    private readonly char _separator;

    public ProtectedPathList(IEnumerable<string> roots, StringComparison comparison, char separator)
    {
        _comparison = comparison;
        _separator = separator;
        _roots = roots
            .Where(root => !string.IsNullOrWhiteSpace(root))
            .Select(root => PathText.TrimEndSeparator(root, separator))
            .Distinct(StringComparer.FromComparison(comparison))
            .ToArray();
    }

    public IReadOnlyList<string> Roots => _roots;

    /// <summary>True if <paramref name="normalizedPath"/> is one of the roots or lies below one.</summary>
    public bool Contains(string normalizedPath) =>
        _roots.Any(root => PathText.IsSameOrUnder(normalizedPath, root, _comparison, _separator));
}

/// <summary>String helpers for paths whose separator and case rules are given explicitly.</summary>
public static class PathText
{
    public static string TrimEndSeparator(string path, char separator)
    {
        var trimmed = path.TrimEnd(separator);
        if (trimmed.Length == 0)
        {
            return separator.ToString(); // "/" stays "/"
        }

        // "C:" was "C:\" – keep the separator so it stays a root.
        return trimmed.Length == 2 && trimmed[1] == ':' ? trimmed + separator : trimmed;
    }

    public static bool IsSameOrUnder(string path, string root, StringComparison comparison, char separator)
    {
        path = TrimEndSeparator(path, separator);
        root = TrimEndSeparator(root, separator);

        if (string.Equals(path, root, comparison))
        {
            return true;
        }

        var prefix = root.EndsWith(separator) ? root : root + separator;
        return path.StartsWith(prefix, comparison);
    }

    /// <summary>The parent folder, or <c>null</c> for a root.</summary>
    public static string? Parent(string path, char separator)
    {
        path = TrimEndSeparator(path, separator);
        var index = path.LastIndexOf(separator);
        if (index < 0 || path.Length == 1 || (path.Length == 3 && path[1] == ':'))
        {
            return null;
        }

        return TrimEndSeparator(index == 0 ? separator.ToString() : path[..index], separator);
    }
}
