using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ByteHop.Core.Files;
using ByteHop.Core.Sessions;
using Xunit;

namespace ByteHop.Core.Tests.Files;

/// <summary>
/// Items from another drive go into a hidden folder at the top of that drive, so deleting a big file
/// there is a quick move instead of a copy to the app's drive. Drives are simulated by folders.
/// </summary>
public sealed class VolumeTrashTests : IDisposable
{
    private readonly TestFolder _folder = new();
    private readonly ManualTime _time = new();

    private string DriveC => _folder.Combine("C");

    private string DriveD => _folder.Combine("D");

    private string MainTrash => Path.Combine(DriveC, "data", "Trash");

    private string HiddenTrashOnD => Path.Combine(DriveD, TrashStore.VolumeFolderName);

    public void Dispose() => _folder.Dispose();

    private TrashStore NewTrash(params string[] roots) =>
        new(MainTrash, _time, () => roots.Length > 0 ? roots : [DriveC, DriveD]);

    [Fact]
    public void An_item_on_another_drive_waits_at_the_top_of_that_drive()
    {
        var file = _folder.CreateFile(Path.Combine("D", "Filme", "Urlaub.mp4"), "film");
        var trash = NewTrash();

        var entry = trash.Move(file, "RedOwl");

        Assert.True(File.Exists(Path.Combine(HiddenTrashOnD, entry.Id, "Urlaub.mp4")));
        Assert.False(Directory.Exists(MainTrash) && Directory.EnumerateFileSystemEntries(MainTrash).Any());
        Assert.Equal(entry.Id, Assert.Single(trash.List()).Id);

        Assert.Equal(file, trash.Restore(entry.Id));
        Assert.Equal("film", File.ReadAllText(file));
        Assert.Empty(trash.List());
    }

    [Fact]
    public void An_item_on_the_apps_drive_goes_into_the_main_folder()
    {
        var file = _folder.CreateFile(Path.Combine("C", "Bilder", "a.jpg"));
        var trash = NewTrash();

        var entry = trash.Move(file);

        Assert.True(File.Exists(Path.Combine(MainTrash, entry.Id + ".json")));
        Assert.False(Directory.Exists(HiddenTrashOnD));
    }

    [Fact]
    public void The_deepest_mount_point_counts()
    {
        var usb = Path.Combine(DriveC, "media", "usb");
        var file = _folder.CreateFile(Path.Combine("C", "media", "usb", "a.txt"));
        var trash = NewTrash(DriveC, usb);

        var entry = trash.Move(file);

        Assert.True(File.Exists(Path.Combine(usb, TrashStore.VolumeFolderName, entry.Id + ".json")));
    }

    [Fact]
    public void Without_rights_on_the_drive_the_main_folder_takes_the_item()
    {
        // A file where the hidden folder would go makes creating it fail, like a read-only drive.
        _folder.CreateFile(Path.Combine("D", TrashStore.VolumeFolderName));
        var file = _folder.CreateFile(Path.Combine("D", "a.txt"), "abc");
        var trash = NewTrash();

        var entry = trash.Move(file);

        Assert.True(File.Exists(Path.Combine(MainTrash, entry.Id, "a.txt")));
        Assert.Single(trash.List());
    }

    [Fact]
    public void Expired_items_leave_every_drive_and_clearing_empties_all()
    {
        var trash = NewTrash();
        trash.Move(_folder.CreateFile(Path.Combine("C", "old.txt")));
        trash.Move(_folder.CreateFile(Path.Combine("D", "old.txt")));
        _time.Advance(TimeSpan.FromDays(31));
        trash.Move(_folder.CreateFile(Path.Combine("C", "new.txt")));
        trash.Move(_folder.CreateFile(Path.Combine("D", "new.txt")));

        Assert.Equal(2, trash.Purge());
        Assert.Equal(["new.txt", "new.txt"], trash.List().Select(e => e.Name));

        trash.Clear();
        Assert.Empty(trash.List());
        Assert.Empty(Directory.GetFileSystemEntries(HiddenTrashOnD));
    }

    [Fact]
    public void Items_in_the_trash_of_an_earlier_version_stay_listed_and_can_go_back()
    {
        var former = _folder.Combine("roaming", "Trash");
        var file = _folder.CreateFile(Path.Combine("C", "Brief.txt"), "alt");
        var old = new TrashStore(former, _time).Move(file);
        var trash = new TrashStore(MainTrash, _time, () => [DriveC, DriveD], [former]);

        Assert.Equal(old.Id, Assert.Single(trash.List()).Id);
        trash.Restore(old.Id);
        Assert.Equal("alt", File.ReadAllText(file));
    }

    [Fact]
    public async Task The_hidden_trash_is_neither_listed_nor_reachable_through_a_share()
    {
        _folder.CreateFile(Path.Combine("D", TrashStore.VolumeFolderName, "id1", "geheim.txt"));
        _folder.CreateFile(Path.Combine("D", "Musik", "a.mp3"));
        var device = TestDevices.CreateDesktop(_folder.Combine("data"));
        var share = new Share("d", "D", new FileRef(DriveD));

        var entries = await device.ListAsync(new FileRef(DriveD));

        Assert.Equal(["Musik"], entries.Select(e => e.Name));
        var denied = Assert.Throws<RequestDeniedException>(() =>
            device.ResolveInShare(share, TrashStore.VolumeFolderName + "/id1/geheim.txt"));
        Assert.Equal(DenialReason.NotFound, denied.Reason);
    }

    [Fact]
    public void An_item_claiming_to_come_from_another_drive_only_ever_goes_back_onto_its_own_drive()
    {
        var startup = Path.Combine(DriveC, "Startup", "evil.exe");
        Directory.CreateDirectory(Path.Combine(HiddenTrashOnD, "abc123"));
        File.WriteAllText(Path.Combine(HiddenTrashOnD, "abc123", "evil.exe"), "payload");
        File.WriteAllText(Path.Combine(HiddenTrashOnD, "abc123.json"),
            $$"""{"Id":"abc123","OriginalPath":{{System.Text.Json.JsonSerializer.Serialize(startup)}},"DeletedAt":"2026-01-01T00:00:00+00:00","IsDirectory":false}""");
        var trash = NewTrash();

        var entry = Assert.Single(trash.List());
        var restored = trash.Restore(entry.Id);

        Assert.Equal(entry.OriginalPath, restored);
        Assert.True(restored.StartsWith(DriveD + Path.DirectorySeparatorChar, StringComparison.Ordinal), restored);
        Assert.Equal("payload", File.ReadAllText(restored));
        Assert.False(File.Exists(startup));
    }

    [Fact]
    public void A_drive_with_another_letter_gets_its_items_back_at_the_same_place()
    {
        var file = _folder.CreateFile(Path.Combine("D", "Filme", "Urlaub.mp4"), "film");
        var entry = NewTrash().Move(file);
        var description = Path.Combine(HiddenTrashOnD, entry.Id + ".json");
        // As if the drive had been E: when the file was deleted.
        var formerRoot = _folder.Combine("E");
        File.WriteAllText(description, System.Text.Json.JsonSerializer.Serialize(entry with
        {
            OriginalPath = Path.Combine(formerRoot, "Filme", "Urlaub.mp4"), VolumeRoot = formerRoot,
        }));

        Assert.Equal(file, NewTrash().Restore(entry.Id));
        Assert.Equal("film", File.ReadAllText(file));
    }

    [Fact]
    public void Descriptions_the_app_never_wrote_are_ignored_and_do_not_stop_purging()
    {
        Directory.CreateDirectory(HiddenTrashOnD);
        // An id the app would never write, and one without any path, both old enough to be purged.
        File.WriteAllText(Path.Combine(HiddenTrashOnD, "x.json"),
            """{"Id":"../x","OriginalPath":"/tmp/x","DeletedAt":"2000-01-01T00:00:00+00:00","IsDirectory":false}""");
        File.WriteAllText(Path.Combine(HiddenTrashOnD, "y.json"), """{"Id":"y","DeletedAt":"2000-01-01T00:00:00+00:00"}""");
        var trash = NewTrash();

        Assert.Empty(trash.List());
        Assert.Equal(0, trash.Purge());
    }
}
