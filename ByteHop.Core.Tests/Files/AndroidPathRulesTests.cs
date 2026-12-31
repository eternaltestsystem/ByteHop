using ByteHop.Core.Files;
using Xunit;

namespace ByteHop.Core.Tests.Files;

public class AndroidPathRulesTests
{
    private static readonly string[] Roots = ["/storage/emulated/0", "/storage/1234-5678"];

    [Theory]
    [InlineData("/storage/emulated/0")]
    [InlineData("/storage/emulated/0/")]
    [InlineData("/storage/emulated/0/Download")]
    [InlineData("/storage/emulated/0/notes.txt")]
    [InlineData("/storage/1234-5678/DCIM")]
    public void Storage_root_and_its_top_level_are_protected(string path)
    {
        Assert.True(AndroidPathRules.IsProtected(path, Roots));
    }

    [Theory]
    [InlineData("/storage/emulated/0/Download/photo.jpg")]
    [InlineData("/storage/emulated/0/DCIM/Camera/IMG_0001.jpg")]
    [InlineData("/storage/1234-5678/Music/song.mp3")]
    [InlineData("/storage/emulated/0/Documents/Rechnung.pdf")]
    [InlineData("/storage/emulated/0/Documents/2026/Rechnung.pdf")]
    public void Folders_on_the_top_level_are_usable_inside(string path)
    {
        Assert.False(AndroidPathRules.IsProtected(path, Roots));
    }

    [Theory]
    [InlineData("/system/app")]
    [InlineData("/data/data/com.other.app/files/secret")]
    [InlineData("/storage/emulated/1/Download/x")]
    [InlineData("/storage/emulated")]
    public void Everything_outside_the_shared_storage_is_protected(string path)
    {
        Assert.True(AndroidPathRules.IsProtected(path, Roots));
    }

    [Theory]
    [InlineData("/storage/1234-5678/Android/data/com.example/files", "/storage/1234-5678")]
    [InlineData("/storage/emulated/0/Android/data/com.example/files", "/storage/emulated/0")]
    [InlineData("/data/user/0/com.example/files", null)]
    public void Storage_root_from_app_folder(string appFolder, string? expected)
    {
        Assert.Equal(expected, AndroidPathRules.StorageRootFromAppFolder(appFolder));
    }

    [Theory]
    [InlineData("/storage/emulated/0/Android/data/com.other.app/files/plugin.so")]
    [InlineData("/storage/emulated/0/Android/obb/com.other.app/main.obb")]
    [InlineData("/storage/emulated/0/Android/media/com.whatsapp/x.jpg")]
    [InlineData("/storage/1234-5678/Android/data")]
    public void Nothing_is_written_into_the_folders_of_apps(string path)
    {
        Assert.True(AndroidPathRules.IsProtected(path, Roots));
    }

    [Theory]
    [InlineData("/storage/emulated/0/Android/data", true)]
    [InlineData("/storage/emulated/0/Android/data/com.other.app/files", true)]
    [InlineData("/storage/1234-5678/Android/obb/x", true)]
    [InlineData("/storage/emulated/0/Android/media/com.whatsapp/x.jpg", false)]
    [InlineData("/storage/emulated/0/Download/Android/data/x", false)]
    [InlineData("/storage/emulated/0/Androidx/data", false)]
    public void Other_apps_data_stays_out_of_sight(string path, bool hidden)
    {
        Assert.Equal(hidden, AndroidPathRules.IsAppDataPath(path, Roots));
    }
}
