using System;
using System.Globalization;
using System.Text;

namespace ByteHop.Core.Naming;

/// <summary>
/// What a device name looks like, as far as the eye can tell: two names with the same skeleton pass for the
/// same name. "Pаpa-PC" with a Cyrillic а, "PAPA‐PC" with another dash or "Papa-PC" with an invisible filler
/// all give the skeleton of "Papa-PC", so a device cannot pose as a known one under a name that only looks
/// the same.
/// </summary>
public static class NameSkeleton
{
    /// <summary>Names come again and again (every announcement, every refresh of the list): worked out once.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Known = new(StringComparer.Ordinal);

    public static string Of(string name)
    {
        if (Known.TryGetValue(name, out var known))
        {
            return known;
        }

        if (Known.Count > 10_000)
        {
            Known.Clear(); // names made up by the thousand must not fill the memory
        }

        return Known[name] = Build(name);
    }

    private static string Build(string name)
    {
        var text = name.Normalize(NormalizationForm.FormKC); // full-width letters, ligatures, superscripts
        var skeleton = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(c);
            if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format
                    or UnicodeCategory.Control or UnicodeCategory.SpaceSeparator
                || char.IsWhiteSpace(c) || Files.FileNames.IsDeceptive(c))
            {
                continue; // accents, invisible characters and spaces do not tell names apart
            }

            skeleton.Append(category == UnicodeCategory.DashPunctuation ? '-' : Fold(char.ToLowerInvariant(c)));
        }

        return skeleton.ToString();
    }

    /// <summary>Letters of other scripts and digits that look like Latin letters, as their Latin twin.</summary>
    private static char Fold(char c) => c switch
    {
        // Cyrillic
        'а' => 'a', 'в' => 'b', 'е' or 'ё' => 'e', 'к' => 'k', 'м' => 'm', 'н' => 'h', 'о' => 'o', 'р' => 'p',
        'с' => 'c', 'т' => 't', 'у' => 'y', 'х' => 'x', 'ѕ' => 's', 'і' or 'ї' => 'l', 'ј' => 'j', 'ԁ' => 'd',
        'һ' => 'h', 'ӏ' => 'l', 'ԛ' => 'q', 'ԝ' => 'w', 'ь' => 'b',
        // Greek
        'α' => 'a', 'β' => 'b', 'ε' => 'e', 'η' => 'n', 'ι' => 'l', 'κ' => 'k', 'μ' => 'u', 'ν' => 'v', 'ο' => 'o',
        'ρ' => 'p', 'τ' => 't', 'υ' => 'u', 'χ' => 'x', 'ω' => 'w', 'ϲ' => 'c', 'ζ' => 'z',
        // Latin look-alikes and digits
        'ı' or 'ɩ' or 'i' or '1' or '|' or 'ǀ' => 'l',
        '0' => 'o',
        'ɡ' => 'g',
        'ſ' => 'f',
        _ => c,
    };
}
