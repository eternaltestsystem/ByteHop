using System;
using System.Globalization;
using System.IO;
using ByteHop.Core.Settings;
using Xunit;

namespace ByteHop.Core.Tests.Settings;

public class SettingsStoreTests
{
    [Fact]
    public void The_settings_with_the_device_key_are_readable_for_the_own_user_only()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // the profile folder already keeps other users out
        }

        using var folder = new TestFolder();
        var path = folder.Combine("settings.json");

        new SettingsStore(path).LoadOrCreate(CultureInfo.GetCultureInfo("de-DE"));

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
    }

    [Fact]
    public void First_start_creates_id_name_and_safe_defaults()
    {
        using var folder = new TestFolder();
        var store = new SettingsStore(folder.Combine("settings.json"));

        var settings = store.LoadOrCreate(CultureInfo.GetCultureInfo("de-DE"));

        Assert.Equal(12, settings.DeviceId.Length);
        Assert.False(string.IsNullOrWhiteSpace(settings.GeneratedName));
        Assert.Equal("de", settings.Language);
        Assert.False(settings.AllowPush);
        Assert.False(settings.AllowDelete);
        Assert.True(settings.ConfirmEach);
        Assert.Equal(5, settings.DeleteModeMinutes);
        Assert.False(settings.AutoUpdate);
        Assert.Empty(settings.SharedFolders);
        Assert.True(File.Exists(folder.Combine("settings.json")));
    }

    [Fact]
    public void The_name_stays_the_same_on_every_start()
    {
        using var folder = new TestFolder();
        var path = folder.Combine("settings.json");

        var first = new SettingsStore(path).LoadOrCreate();
        var second = new SettingsStore(path).LoadOrCreate();

        Assert.Equal(first.GeneratedName, second.GeneratedName);
        Assert.Equal(first.DeviceId, second.DeviceId);
    }

    [Fact]
    public void A_name_from_the_old_two_word_lists_is_kept()
    {
        using var folder = new TestFolder();
        var path = folder.Combine("settings.json");
        var settings = new SettingsStore(path).LoadOrCreate();
        settings.GeneratedName = "AmberBadger";
        new SettingsStore(path).Save(settings);

        Assert.Equal("AmberBadger", new SettingsStore(path).LoadOrCreate().GeneratedName);
    }

    [Fact]
    public void Saved_changes_are_loaded_again()
    {
        using var folder = new TestFolder();
        var store = new SettingsStore(folder.Combine("settings.json"));
        var settings = store.LoadOrCreate();
        settings.CustomName = "Papas Laptop";
        settings.AllowPush = true;
        settings.SharedFolders.Add("/home/papa/Bilder");
        settings.AutoUpdate = true;
        store.Save(settings);

        var loaded = store.LoadOrCreate();

        Assert.Equal("Papas Laptop", loaded.DisplayName);
        Assert.True(loaded.AllowPush);
        Assert.True(loaded.AutoUpdate);
        Assert.Equal(new[] { "/home/papa/Bilder" }, loaded.SharedFolders);
    }

    [Theory]
    [InlineData("de-DE", "de")]
    [InlineData("de-AT", "de")]
    [InlineData("en-US", "en")]
    [InlineData("fr-FR", "en")]
    [InlineData("tr-TR", "en")]
    public void First_language_is_the_system_language_if_German_or_English_else_English(string culture,
        string expected)
    {
        Assert.Equal(expected, SettingsStore.PickLanguage(CultureInfo.GetCultureInfo(culture)));
    }

    [Fact]
    public void A_damaged_file_does_not_stop_the_start()
    {
        using var folder = new TestFolder();
        var path = folder.CreateFile("settings.json", "{ not json");

        var settings = new SettingsStore(path).LoadOrCreate();

        Assert.False(string.IsNullOrWhiteSpace(settings.DeviceId));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(5, 5)]
    [InlineData(60, 60)]
    [InlineData(500, 60)]
    public void Delete_mode_lasts_1_to_60_minutes(int configured, int expected)
    {
        var settings = new DeviceSettings { DeleteModeMinutes = configured };

        Assert.Equal(TimeSpan.FromMinutes(expected), settings.DeleteModeDuration);
    }

    [Fact]
    public void A_blank_custom_name_falls_back_to_the_random_name()
    {
        var settings = new DeviceSettings { GeneratedName = "BlueFoxRiver", CustomName = "   " };

        Assert.Equal("BlueFoxRiver", settings.DisplayName);
    }
}
