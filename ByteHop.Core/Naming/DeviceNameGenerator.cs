using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;

namespace ByteHop.Core.Naming;

/// <summary>
/// Random device names made of 3 or 4 English words without spaces, for example <c>BlueFoxRiver</c>.
/// The words come from fixed lists of 40 each; the result is stored once and kept on every start.
/// New words go at the end of a list, so tests that pick by position keep their names.
/// </summary>
public static class DeviceNameGenerator
{
    public const int MinWords = 3;
    public const int MaxWords = 4;

    public static readonly IReadOnlyList<string> Moods =
    [
        "Brave", "Calm", "Clever", "Cozy", "Eager", "Gentle", "Happy", "Jolly", "Kind", "Lucky",
        "Mellow", "Merry", "Proud", "Quick", "Quiet", "Sleepy", "Swift", "Tiny", "Witty", "Wild",
        "Bold", "Bright", "Busy", "Cheery", "Cool", "Fair", "Fond", "Glad", "Grand", "Keen",
        "Neat", "Noble", "Plucky", "Shy", "Sly", "Snug", "Spry", "Sunny", "Zany", "Zesty",
    ];

    public static readonly IReadOnlyList<string> Colors =
    [
        "Amber", "Black", "Blue", "Bronze", "Coral", "Golden", "Green", "Grey", "Indigo", "Ivory",
        "Jade", "Lime", "Olive", "Orange", "Pink", "Purple", "Red", "Ruby", "Silver", "White",
        "Ash", "Azure", "Beige", "Cream", "Cyan", "Lilac", "Mint", "Navy", "Onyx", "Peach",
        "Pearl", "Plum", "Rose", "Rust", "Sage", "Sand", "Slate", "Snow", "Tan", "Teal",
    ];

    public static readonly IReadOnlyList<string> Animals =
    [
        "Badger", "Bear", "Beaver", "Crane", "Deer", "Dolphin", "Eagle", "Falcon", "Fox", "Hare",
        "Hawk", "Heron", "Lynx", "Moose", "Otter", "Owl", "Panda", "Raven", "Seal", "Wolf",
        "Bat", "Bee", "Bison", "Boar", "Cat", "Crow", "Duck", "Elk", "Finch", "Frog",
        "Gecko", "Goat", "Koala", "Lark", "Lion", "Mole", "Puma", "Swan", "Tiger", "Yak",
    ];

    public static readonly IReadOnlyList<string> Places =
    [
        "Bay", "Brook", "Canyon", "Cliff", "Cloud", "Coast", "Dune", "Field", "Forest", "Glacier",
        "Harbor", "Hill", "Lake", "Meadow", "Mountain", "Ocean", "River", "Stone", "Valley", "Wave",
        "Beach", "Bluff", "Cave", "Creek", "Delta", "Fjord", "Glen", "Grove", "Inlet", "Isle",
        "Marsh", "Mesa", "Moor", "Peak", "Pond", "Reef", "Ridge", "Rock", "Shore", "Woods",
    ];

    /// <summary>The four word lists; a name takes at most one word from each.</summary>
    public static IReadOnlyList<IReadOnlyList<string>> Categories => [Moods, Colors, Animals, Places];

    /// <summary>
    /// 3 or 4 words, each from another list. With 3 words a random list is left out, and the order of
    /// the lists is random too, so "FoxBlueRiver" is as likely as "BlueFoxRiver". The words of all lists
    /// differ, so every name has only one reading and no two choices give the same name.
    /// </summary>
    public static string Generate() => Generate(RandomNumberGenerator.GetInt32);

    /// <param name="next">Returns a number from 0 up to, not including, the given maximum.</param>
    internal static string Generate(Func<int, int> next)
    {
        var wordCount = MinWords + next(MaxWords - MinWords + 1);
        var lists = new List<IReadOnlyList<string>>(Categories);
        while (lists.Count > wordCount)
        {
            lists.RemoveAt(next(lists.Count));
        }

        // Fisher-Yates shuffle.
        for (var i = lists.Count - 1; i > 0; i--)
        {
            var j = next(i + 1);
            (lists[i], lists[j]) = (lists[j], lists[i]);
        }

        return string.Concat(lists.Select(list => Pick(list, next)));
    }

    private static string Pick(IReadOnlyList<string> words, Func<int, int> next) => words[next(words.Count)];
}
