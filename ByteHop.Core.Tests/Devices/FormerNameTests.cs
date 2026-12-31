using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ByteHop.Core.Devices;
using ByteHop.Core.Files;
using Xunit;

namespace ByteHop.Core.Tests.Devices;

/// <summary>
/// The app was called FileBridge, then FileHop. Data, trash items and unfinished files from that time
/// are still found under their former names.
/// </summary>
public sealed class FormerNameTests
{
    [Theory]
    [InlineData("FileHop")]
    [InlineData("FileBridge")]
    public void A_former_data_folder_moves_to_the_new_name(string former)
    {
        using var folder = new TestFolder();
        folder.CreateFile($"{former}/settings.json", "{}");

        DesktopDevice.MoveFormerDataDirectories(folder.Path);

        Assert.Equal("{}", File.ReadAllText(folder.Combine("ByteHop", "settings.json")));
        Assert.False(Directory.Exists(folder.Combine(former)));
    }

    [Fact]
    public void With_two_former_folders_the_newer_one_wins()
    {
        using var folder = new TestFolder();
        folder.CreateFile("FileBridge/settings.json", "oldest");
        folder.CreateFile("FileHop/settings.json", "newer");

        DesktopDevice.MoveFormerDataDirectories(folder.Path);

        Assert.Equal("newer", File.ReadAllText(folder.Combine("ByteHop", "settings.json")));
        Assert.Equal("oldest", File.ReadAllText(folder.Combine("FileBridge", "settings.json")));
    }

    [Fact]
    public void An_existing_new_data_folder_is_left_alone()
    {
        using var folder = new TestFolder();
        folder.CreateFile("FileHop/settings.json", "old");
        folder.CreateFile("ByteHop/settings.json", "new");

        DesktopDevice.MoveFormerDataDirectories(folder.Path);

        Assert.Equal("new", File.ReadAllText(folder.Combine("ByteHop", "settings.json")));
        Assert.Equal("old", File.ReadAllText(folder.Combine("FileHop", "settings.json")));
    }

    [Fact]
    public void Without_a_former_data_folder_nothing_is_created()
    {
        using var folder = new TestFolder();

        DesktopDevice.MoveFormerDataDirectories(folder.Path);

        Assert.False(Directory.Exists(folder.Combine("ByteHop")));
    }

    [Theory]
    [InlineData(".FileHop-Trash")]
    [InlineData(".FileBridge-Trash")]
    public void Items_in_a_former_hidden_trash_of_a_drive_are_listed_and_restored(string formerFolder)
    {
        using var folder = new TestFolder();
        var driveC = folder.Combine("C");
        var driveD = folder.Combine("D");
        var file = folder.CreateFile("D/Filme/Urlaub.mp4", "film");
        var trash = new TrashStore(Path.Combine(driveC, "data", "Trash"), new ManualTime(), () => [driveC, driveD]);
        var entry = trash.Move(file);
        Directory.Move(Path.Combine(driveD, TrashStore.VolumeFolderName), Path.Combine(driveD, formerFolder));

        Assert.Equal(entry.Id, Assert.Single(trash.List()).Id);
        Assert.Equal(file, trash.Restore(entry.Id));
        Assert.Equal("film", File.ReadAllText(file));
    }

    [Fact]
    public async Task Listing_hides_former_trash_folders_and_former_unfinished_files()
    {
        using var folder = new TestFolder();
        folder.CreateFile("a.txt");
        folder.CreateFile("half.bin.filebridge-part");
        folder.CreateFile("other.bin.filehop-part");
        Directory.CreateDirectory(folder.Combine(".FileBridge-Trash"));
        Directory.CreateDirectory(folder.Combine(".FileHop-Trash"));
        Directory.CreateDirectory(folder.Combine(TrashStore.VolumeFolderName));

        var entries = await LocalFileSystem.ListAsync(folder.Path);

        Assert.Equal(["a.txt"], entries.Select(e => e.Name).ToArray());
    }
}
