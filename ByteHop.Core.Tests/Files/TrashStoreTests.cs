using System;
using System.Linq;
using System.IO;
using ByteHop.Core.Files;
using Xunit;

namespace ByteHop.Core.Tests.Files;

public class TrashStoreTests
{
    [Fact]
    public void Move_takes_the_file_away_and_lists_it()
    {
        using var folder = new TestFolder();
        var file = folder.CreateFile("share/report.txt", "content");
        var trash = new TrashStore(folder.Combine("trash"), new ManualTime());

        var entry = trash.Move(file);

        Assert.False(File.Exists(file));
        var listed = Assert.Single(trash.List());
        Assert.Equal(entry.Id, listed.Id);
        Assert.Equal(file, listed.OriginalPath);
        Assert.False(listed.IsDirectory);
    }

    [Fact]
    public void Restore_puts_the_file_back_with_its_content()
    {
        using var folder = new TestFolder();
        var file = folder.CreateFile("share/report.txt", "content");
        var trash = new TrashStore(folder.Combine("trash"), new ManualTime());
        var entry = trash.Move(file);

        trash.Restore(entry.Id);

        Assert.Equal("content", File.ReadAllText(file));
        Assert.Empty(trash.List());
    }

    [Fact]
    public void Restore_creates_a_missing_folder_again()
    {
        using var folder = new TestFolder();
        var file = folder.CreateFile("share/sub/report.txt");
        var trash = new TrashStore(folder.Combine("trash"), new ManualTime());
        var entry = trash.Move(file);
        Directory.Delete(folder.Combine("share", "sub"));

        trash.Restore(entry.Id);

        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Restore_does_not_overwrite_a_new_file_with_the_same_name()
    {
        using var folder = new TestFolder();
        var file = folder.CreateFile("share/report.txt", "old");
        var trash = new TrashStore(folder.Combine("trash"), new ManualTime());
        var entry = trash.Move(file);
        File.WriteAllText(file, "new");

        Assert.Throws<IOException>(() => trash.Restore(entry.Id));
        Assert.Equal("new", File.ReadAllText(file));
    }

    [Fact]
    public void Folders_go_to_the_trash_with_their_content()
    {
        using var folder = new TestFolder();
        folder.CreateFile("share/photos/a.jpg");
        folder.CreateFile("share/photos/2026/b.jpg");
        var trash = new TrashStore(folder.Combine("trash"), new ManualTime());

        var entry = trash.Move(folder.Combine("share", "photos"));
        Assert.False(Directory.Exists(folder.Combine("share", "photos")));

        trash.Restore(entry.Id);
        Assert.True(File.Exists(folder.Combine("share", "photos", "2026", "b.jpg")));
    }

    [Fact]
    public void Purge_removes_items_after_30_days_only()
    {
        using var folder = new TestFolder();
        var time = new ManualTime();
        var trash = new TrashStore(folder.Combine("trash"), time);
        trash.Move(folder.CreateFile("old.txt"));
        time.Advance(TimeSpan.FromDays(20));
        trash.Move(folder.CreateFile("young.txt"));

        time.Advance(TimeSpan.FromDays(10));
        var removed = trash.Purge();

        Assert.Equal(1, removed);
        var left = Assert.Single(trash.List());
        Assert.EndsWith("young.txt", left.OriginalPath);
    }

    [Fact]
    public void Moving_something_that_does_not_exist_fails()
    {
        using var folder = new TestFolder();
        var trash = new TrashStore(folder.Combine("trash"));

        Assert.Throws<FileNotFoundException>(() => trash.Move(folder.Combine("missing.txt")));
    }
}

public class TrashStoreMoreTests
{
    [Fact]
    public void Restore_with_keep_both_uses_a_free_name()
    {
        using var folder = new TestFolder();
        var file = folder.CreateFile("share/report.txt", "old");
        var trash = new TrashStore(folder.Combine("trash"), new ManualTime());
        var entry = trash.Move(file, "RedOwl");
        File.WriteAllText(file, "new");

        var restored = trash.Restore(entry.Id, keepBoth: true);

        Assert.Equal(folder.Combine("share", "report (2).txt"), restored);
        Assert.Equal("old", File.ReadAllText(restored));
        Assert.Equal("new", File.ReadAllText(file));
    }

    [Fact]
    public void Items_can_be_removed_one_by_one_or_all_at_once()
    {
        using var folder = new TestFolder();
        var trash = new TrashStore(folder.Combine("trash"), new ManualTime());
        var a = trash.Move(folder.CreateFile("a.txt", "abc"), "RedOwl");
        trash.Move(folder.CreateFile("b.txt"));
        folder.CreateFile(Path.Combine("c", "d.txt"), "12345");
        trash.Move(folder.Combine("c"));

        Assert.Equal(("RedOwl", 3L), (a.DeletedBy, a.Size));
        Assert.Equal(5L, trash.List().Single(e => e.IsDirectory).Size);

        trash.Delete(a.Id);
        Assert.Equal(2, trash.List().Count);

        trash.Clear();
        Assert.Empty(trash.List());
        Assert.Empty(Directory.GetFileSystemEntries(folder.Combine("trash")));
    }

    /// <summary>On Windows "/" separates as well; before the fix the name came out empty and the move failed.</summary>
    [Theory]
    [InlineData("/")]
    [InlineData("\\")]
    public void A_folder_path_with_a_separator_at_the_end_keeps_its_name(string end)
    {
        if (end == "\\" && !OperatingSystem.IsWindows())
        {
            return; // a backslash is part of the name on Linux
        }

        using var folder = new TestFolder();
        folder.CreateFile(Path.Combine("share", "Urlaub", "a.txt"), "abc");
        var trash = new TrashStore(folder.Combine("trash"), new ManualTime());

        var entry = trash.Move(folder.Combine("share", "Urlaub") + end);

        Assert.Equal("Urlaub", entry.Name);
        Assert.False(Directory.Exists(folder.Combine("share", "Urlaub")));
        Assert.Equal(folder.Combine("share", "Urlaub"), trash.Restore(entry.Id));
        Assert.Equal("abc", File.ReadAllText(folder.Combine("share", "Urlaub", "a.txt")));
    }

    [Fact]
    public void Ids_cannot_point_outside_the_trash()
    {
        using var folder = new TestFolder();
        var trash = new TrashStore(folder.Combine("trash"), new ManualTime());

        Assert.Throws<ArgumentException>(() => trash.Delete("../settings"));
    }
}
