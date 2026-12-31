using System.Collections.Generic;
using ByteHop.Core.Naming;
using ByteHop.Core.Settings;
using Xunit;

namespace ByteHop.Core.Tests.Naming;

/// <summary>A device with the display name of another device is flagged until the user accepts it.</summary>
public sealed class NameWatchTests
{
    private const string Own = "BlueFoxRiver";

    private static IReadOnlySet<string> Check(DeviceSettings settings, params (string Id, string Name)[] peers) =>
        NameWatch.Check(settings, Own, peers, out _);

    [Fact]
    public void The_first_device_with_a_name_owns_it()
    {
        var settings = new DeviceSettings();

        var flagged = NameWatch.Check(settings, Own, [("papa-pc", "Papa")], out var changed);

        Assert.Empty(flagged);
        Assert.True(changed);
        var owner = Assert.Single(settings.NameOwners);
        Assert.Equal(("Papa", "papa-pc"), (owner.Name, owner.DeviceId));
        Assert.Empty(Check(settings, ("papa-pc", "Papa"))); // the owner is never flagged
    }

    [Fact]
    public void A_second_device_with_the_same_name_is_flagged_in_any_spelling()
    {
        var settings = new DeviceSettings();

        var flagged = Check(settings, ("papa-pc", "Papa"), ("fremd", " papa "));

        Assert.Equal(["fremd"], flagged);
    }

    [Fact]
    public void A_known_name_is_flagged_even_when_its_owner_is_not_around()
    {
        var settings = new DeviceSettings();
        Check(settings, ("papa-pc", "Papa"));

        var flagged = NameWatch.Check(settings, Own, [("fremd", "Papa")], out var changed);

        Assert.Equal(["fremd"], flagged);
        Assert.False(changed); // the owner stays the device seen first
        Assert.Equal("papa-pc", Assert.Single(settings.NameOwners).DeviceId);
    }

    [Fact]
    public void A_device_with_the_name_of_this_device_is_flagged()
    {
        Assert.Equal(["fremd"], Check(new DeviceSettings(), ("fremd", "bluefoxriver")));
    }

    [Fact]
    public void An_accepted_device_is_no_longer_flagged_but_others_still_are()
    {
        var settings = new DeviceSettings();
        Check(settings, ("papa-pc", "Papa"));

        NameWatch.Accept(settings, "Papa", "neuer-pc");
        NameWatch.Accept(settings, "PAPA", "neuer-pc");

        Assert.Single(settings.AcceptedNames);
        Assert.Equal(["fremd"], Check(settings, ("neuer-pc", "Papa"), ("fremd", "Papa")));
    }

    [Fact]
    public void Owners_and_accepted_devices_are_kept_across_a_restart()
    {
        using var folder = new TestFolder();
        var store = new SettingsStore(folder.Combine("settings.json"));
        var settings = store.LoadOrCreate();
        Check(settings, ("papa-pc", "Papa"));
        NameWatch.Accept(settings, "Papa", "neuer-pc");
        store.Save(settings);

        var loaded = store.LoadOrCreate();

        Assert.Equal(["fremd"], Check(loaded, ("neuer-pc", "Papa"), ("fremd", "Papa")));
    }

    [Theory]
    [InlineData("P\u0430pa-PC")]          // Cyrillic a
    [InlineData("PAPA\u2010PC")]          // another dash
    [InlineData("Papa-PC\u3164")]         // invisible Hangul filler at the end
    [InlineData("Pa\u00ADpa-PC")]         // soft hyphen
    [InlineData("\uFF30apa-PC")]          // full-width P
    [InlineData("Papa-P\u0421")]          // Cyrillic Es
    [InlineData("Pap\u0430 - PC")]        // spaces around the dash
    public void A_name_that_only_looks_the_same_is_flagged_too(string lookalike)
    {
        var settings = new DeviceSettings();

        var flagged = Check(settings, ("papa-pc", "Papa-PC"), ("fremd", lookalike));

        Assert.Equal(["fremd"], flagged);
    }

    [Fact]
    public void Really_different_names_are_not_flagged()
    {
        var settings = new DeviceSettings();

        Assert.Empty(Check(settings, ("papa-pc", "Papa-PC"), ("mama", "Mama-PC"), ("tablet", "Papa-Tablet")));
    }

    [Fact]
    public void A_flood_of_names_never_pushes_out_the_owner_of_a_known_device()
    {
        var settings = new DeviceSettings();
        Check(settings, ("papa-pc", "Papa-PC"));
        settings.PinnedKeys.Add(new ByteHop.Core.Connection.PinnedKey { DeviceId = "papa-pc", Key = [1] });

        for (var i = 0; i < NameWatch.MaxRemembered + 200; i++)
        {
            Check(settings, ($"x{i}", $"Fake{i}"));
        }

        Assert.True(settings.NameOwners.Count <= NameWatch.MaxRemembered);
        Assert.Equal(["fremd"], Check(settings, ("fremd", "Papa-PC")));
    }
}
