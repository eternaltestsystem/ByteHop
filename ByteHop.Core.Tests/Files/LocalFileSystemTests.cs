using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using ByteHop.Core.Files;
using Xunit;

namespace ByteHop.Core.Tests.Files;

public class LocalFileSystemTests
{
    [Fact]
    public async Task Write_creates_the_folder_and_leaves_no_partial_file()
    {
        using var folder = new TestFolder();
        var target = folder.Combine("new", "file.txt");

        await LocalFileSystem.WriteAsync(target, new MemoryStream(Encoding.UTF8.GetBytes("hello")));

        Assert.Equal("hello", await File.ReadAllTextAsync(target, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(target + LocalFileSystem.PartialSuffix));
    }

    [Fact]
    public async Task List_shows_folders_first_and_hides_partial_files()
    {
        using var folder = new TestFolder();
        folder.CreateFile("b.txt");
        folder.CreateFile("a.txt");
        folder.CreateFile("half.bin" + LocalFileSystem.PartialSuffix);
        Directory.CreateDirectory(folder.Combine("zfolder"));

        var entries = await LocalFileSystem.ListAsync(folder.Path);

        Assert.Equal(new[] { "zfolder", "a.txt", "b.txt" }, entries.Select(e => e.Name).ToArray());
        Assert.True(entries[0].IsDirectory);
        Assert.Equal(4, entries[1].Size);
    }

    [Fact]
    public void Paths_without_links_stay_as_they_are()
    {
        using var folder = new TestFolder();
        var path = Path.Combine(folder.Path, "does", "not", "exist.txt");

        Assert.Equal(path, LocalFileSystem.ResolveLinks(path));
    }
}
