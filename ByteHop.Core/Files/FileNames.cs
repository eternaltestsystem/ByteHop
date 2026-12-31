using System;
using System.Linq;
using System.Text;

namespace ByteHop.Core.Files;

/// <summary>
/// Names that come from another device: made safe before a file is written under them, and before they are shown.
/// </summary>
public static class FileNames
{
    /// <summary>The longest name in bytes most file systems take (ext4, f2fs: 255 bytes; NTFS, exFAT: 255 characters).</summary>
    public const int MaxNameBytes = 255;

    /// <summary>Room for the partial-file suffix and for " (99)" when a name is taken already.</summary>
    private static readonly int ReservedBytes = Encoding.UTF8.GetByteCount(LocalFileSystem.PartialSuffix) + 8;

    /// <summary>Forbidden in names on Windows and on FAT and exFAT memory cards; also on Linux, so files can move on.</summary>
    private static readonly char[] InvalidChars = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];

    private static readonly string[] WindowsDeviceNames =
    [
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
    ];

    /// <summary>
    /// True for characters that are invisible or turn text around: control characters, the direction marks
    /// with which a program named "Rechnung[U+202E]fdp.exe" shows as "Rechnungexe.pdf", and characters that
    /// take up room or none without showing anything (soft hyphen, word joiner, Hangul fillers). The joiners
    /// U+200C and U+200D stay: emoji and Persian or Indic writing need them.
    /// </summary>
    public static bool IsDeceptive(char c) =>
        char.IsControl(c)
        || c is '\u00AD' or '\u034F' or '\u061C' or '\u115F' or '\u1160' or '\u17B4' or '\u17B5' or '\u180E'
            or '\u200B' or '\u200E' or '\u200F' or '\u2028' or '\u2029' or '\u3164' or '\uFEFF' or '\uFFA0'
        || c is >= '\u202A' and <= '\u202E'
        || c is >= '\u2060' and <= '\u206F';

    /// <summary>A name as it may be shown: deceptive characters become "_".</summary>
    public static string ForDisplay(string name) =>
        name.Any(IsDeceptive) ? new string(name.Select(c => IsDeceptive(c) ? '_' : c).ToArray()) : name;

    /// <summary>
    /// A name a file may be written under on this system: no deceptive or forbidden characters, no trailing dots
    /// or spaces, no Windows device name such as CON, and short enough for every file system.
    /// </summary>
    /// <param name="windows">Whether Windows rules for device names apply.</param>
    public static string ToSafeName(string name, bool windows)
    {
        var safe = new string(name.Select(c => IsDeceptive(c) || InvalidChars.Contains(c) ? '_' : c).ToArray());
        safe = safe.TrimEnd('.', ' ');
        if (safe.Length == 0)
        {
            return "_";
        }

        if (windows && IsWindowsDeviceName(safe))
        {
            safe = "_" + safe;
        }

        return Shorten(safe, MaxNameBytes - ReservedBytes);
    }

    /// <summary>"CON", "con.txt", "COM1 .log": names Windows reads as devices, whatever comes after the dot.</summary>
    private static bool IsWindowsDeviceName(string name)
    {
        var stem = name.Split('.')[0].TrimEnd(' ');
        return WindowsDeviceNames.Any(device => device.Equals(stem, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Cuts the part before the extension until the name fits; the same name always gives the same result.</summary>
    private static string Shorten(string name, int maxBytes)
    {
        if (Encoding.UTF8.GetByteCount(name) <= maxBytes)
        {
            return name;
        }

        var dot = name.LastIndexOf('.');
        var extension = dot > 0 && name.Length - dot <= 16 ? name[dot..] : string.Empty;
        var stem = name[..(name.Length - extension.Length)];
        var budget = maxBytes - Encoding.UTF8.GetByteCount(extension) - 1; // 1 for the "~" that marks the cut
        var cut = new StringBuilder();
        var used = 0;
        foreach (var rune in stem.EnumerateRunes())
        {
            if (used + rune.Utf8SequenceLength > budget)
            {
                break;
            }

            cut.Append(rune.ToString());
            used += rune.Utf8SequenceLength;
        }

        return cut.ToString().TrimEnd('.', ' ') + "~" + extension;
    }
}
