using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using ByteHop.Core.Naming;
using Xunit;

namespace ByteHop.Core.Tests.Naming;

public class NamingTests
{
    [Fact]
    public void Generated_names_have_3_or_4_capitalised_words_without_spaces()
    {
        var pattern = new Regex("^([A-Z][a-z]+){3,4}$");
        var counts = new HashSet<int>();

        for (var i = 0; i < 500; i++)
        {
            var name = DeviceNameGenerator.Generate();
            Assert.Matches(pattern, name);
            counts.Add(Regex.Matches(name, "[A-Z]").Count);
        }

        Assert.Equal(new[] { 3, 4 }, counts.Order().ToArray());
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(1, 4)]
    public void The_first_choice_decides_between_3_and_4_words(int wordCountChoice, int expected)
    {
        var first = true;
        var name = DeviceNameGenerator.Generate(_ =>
        {
            if (!first)
            {
                return 0;
            }

            first = false;
            return wordCountChoice;
        });

        Assert.Equal(expected, Split(name).Count);
    }

    [Fact]
    public void Lists_their_order_and_the_one_left_out_are_random()
    {
        var categoryOf = DeviceNameGenerator.Categories
            .SelectMany((list, index) => list.Select(word => (word, index)))
            .ToDictionary(pair => pair.word, pair => pair.index);
        var seenAt = new HashSet<(int Category, int Position)>();
        var leftOut = new HashSet<int>();

        for (var i = 0; i < 3000; i++)
        {
            var categories = Split(DeviceNameGenerator.Generate()).Select(word => categoryOf[word]).ToList();

            Assert.Equal(categories.Count, categories.Distinct().Count());
            for (var position = 0; position < categories.Count; position++)
            {
                seenAt.Add((categories[position], position));
            }

            if (categories.Count == 3)
            {
                leftOut.Add(Enumerable.Range(0, 4).Single(c => !categories.Contains(c)));
            }
        }

        // Every list shows up at each of the four places, and each one is sometimes left out.
        Assert.Equal(16, seenAt.Count);
        Assert.Equal(4, leftOut.Count);
    }

    private static List<string> Split(string name) =>
        Regex.Matches(name, "[A-Z][a-z]+").Select(match => match.Value).ToList();

    [Fact]
    public void All_words_are_single_capitalised_English_words()
    {
        var all = DeviceNameGenerator.Moods.Concat(DeviceNameGenerator.Colors)
            .Concat(DeviceNameGenerator.Animals).Concat(DeviceNameGenerator.Places).ToList();

        Assert.All(all, word => Assert.Matches("^[A-Z][a-z]+$", word));
        Assert.Equal(all.Count, all.Distinct().Count());
    }

    [Fact]
    public void Every_list_has_40_words_and_the_longest_name_fits_the_limit()
    {
        IReadOnlyList<string>[] lists =
            [DeviceNameGenerator.Moods, DeviceNameGenerator.Colors, DeviceNameGenerator.Animals, DeviceNameGenerator.Places];

        Assert.All(lists, list => Assert.Equal(40, list.Count));
        var longest = lists.Sum(list => list.Max(word => word.Length));
        Assert.True(longest <= DeviceName.MaxLength, $"Longest name has {longest} characters.");
    }

    [Fact]
    public void Clashing_names_get_the_machine_name_appended()
    {
        var names = PeerDisplayNames.Build(
        [
            new NamedDevice("a", "BlueFoxRiver", "DESKTOP-1"),
            new NamedDevice("b", "bluefoxriver", "Pixel 8"),
            new NamedDevice("c", "RedOwl", "LAPTOP"),
        ]);

        Assert.Equal("BlueFoxRiver (DESKTOP-1)", names["a"]);
        Assert.Equal("bluefoxriver (Pixel 8)", names["b"]);
        Assert.Equal("RedOwl", names["c"]);
    }
}
