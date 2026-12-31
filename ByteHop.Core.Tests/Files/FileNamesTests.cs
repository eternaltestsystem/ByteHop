using System.Linq;
using System.Text;
using ByteHop.Core.Files;
using ByteHop.Core.Naming;
using Xunit;

namespace ByteHop.Core.Tests.Files;

/// <summary>Names from another device: written to disk only in a safe form, and shown without hidden tricks.</summary>
public sealed class FileNamesTests
{
    private const string RightToLeft = "\u202E";

    private static readonly int Limit = FileNames.MaxNameBytes - Encoding.UTF8.GetByteCount(LocalFileSystem.PartialSuffix) - 8;

    [Theory]
    [InlineData("Rechnung" + RightToLeft + "fdp.exe", "Rechnung_fdp.exe")]
    [InlineData("zwei\nZeilen.txt", "zwei_Zeilen.txt")]
    [InlineData("Foto.jpg", "Foto.jpg")]
    public void A_name_is_shown_without_invisible_or_reversing_characters(string name, string shown) =>
        Assert.Equal(shown, FileNames.ForDisplay(name));

    [Theory]
    [InlineData("a:b?.txt", "a_b_.txt")]
    [InlineData("Rechnung" + RightToLeft + "fdp.exe", "Rechnung_fdp.exe")]
    [InlineData("Notiz. ", "Notiz")]
    [InlineData("...", "_")]
    [InlineData("CONSOLE.txt", "CONSOLE.txt")]
    public void A_name_is_written_without_forbidden_characters(string name, string written) =>
        Assert.Equal(written, FileNames.ToSafeName(name, windows: false));

    [Theory]
    [InlineData("CON", "_CON")]
    [InlineData("con.txt", "_con.txt")]
    [InlineData("COM1 .log", "_COM1 .log")]
    [InlineData("nul.tar.gz", "_nul.tar.gz")]
    [InlineData("Console.txt", "Console.txt")]
    public void Windows_device_names_get_a_prefix(string name, string written) =>
        Assert.Equal(written, FileNames.ToSafeName(name, windows: true));

    [Fact]
    public void A_device_name_is_left_alone_on_other_systems() =>
        Assert.Equal("CON", FileNames.ToSafeName("CON", windows: false));

    [Theory]
    [InlineData("a", ".jpg")]
    [InlineData("ä", ".txt")]
    public void A_long_name_is_cut_before_its_extension_and_always_the_same_way(string letter, string extension)
    {
        var name = string.Concat(Enumerable.Repeat(letter, 300)) + extension;

        var written = FileNames.ToSafeName(name, windows: false);

        Assert.True(Encoding.UTF8.GetByteCount(written) <= Limit);
        Assert.EndsWith("~" + extension, written);
        Assert.Equal(written, FileNames.ToSafeName(name, windows: false));
    }

    [Fact]
    public void Cutting_never_splits_a_character()
    {
        var name = string.Concat(Enumerable.Repeat("😀", 100)) + ".png";

        var written = FileNames.ToSafeName(name, windows: false);

        Assert.True(Encoding.UTF8.GetByteCount(written) <= Limit);
        Assert.Equal(written, Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(written)));
        Assert.EndsWith("~.png", written);
    }

    [Fact]
    public void A_device_name_loses_characters_that_turn_it_around() =>
        Assert.Equal("Papafdp", DeviceName.Limit("Papa" + RightToLeft + "fdp"));
}
