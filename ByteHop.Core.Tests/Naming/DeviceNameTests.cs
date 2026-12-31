using System;
using System.Net;
using ByteHop.Core.Naming;
using ByteHop.Core.Sessions;
using ByteHop.Core.Settings;
using Xunit;

namespace ByteHop.Core.Tests.Naming;

/// <summary>Device names are at most 30 characters, so they fit the connection bar on a phone.</summary>
public class DeviceNameTests
{
    private const string LongName = "DerEinzigWahreUndCoolsteClientVonNichtUser";

    [Fact]
    public void A_long_name_is_cut_to_30_characters()
    {
        Assert.Equal("DerEinzigWahreUndCoolsteClient", DeviceName.Limit(LongName));
    }

    [Fact]
    public void A_short_name_only_loses_surrounding_spaces()
    {
        Assert.Equal("Papas PC", DeviceName.Limit("  Papas PC "));
    }

    [Fact]
    public void An_emoji_at_the_cut_is_not_split()
    {
        var name = new string('a', 29) + "\U0001F600";

        Assert.Equal(new string('a', 29), DeviceName.Limit(name));
    }

    [Fact]
    public void A_custom_name_saved_by_an_older_version_is_shown_cut()
    {
        var settings = new DeviceSettings { GeneratedName = "BlueFoxRiver", CustomName = LongName };

        Assert.Equal(30, settings.DisplayName.Length);
    }

    [Fact]
    public void A_long_name_from_another_device_is_cut()
    {
        var peer = new Peer("id", LongName, "PC", IPAddress.Loopback, 47813);

        Assert.Equal("DerEinzigWahreUndCoolsteClient", peer.Name);
    }

    [Fact]
    public void Everything_else_another_device_says_about_itself_is_cleaned_and_cut()
    {
        const char rightToLeft = (char)0x202E;
        var peer = new Peer("id" + rightToLeft + new string('i', 500), "Name", "Papas" + rightToLeft + new string('m', 500),
            IPAddress.Loopback, 47813, "Lin" + rightToLeft + new string('x', 500));

        Assert.Equal(64, peer.Id.Length);
        Assert.Equal(64, peer.MachineName.Length);
        Assert.Equal(16, peer.Platform.Length);
        Assert.False((peer.Id + peer.MachineName + peer.Platform).Contains(rightToLeft));
        Assert.StartsWith("Papasm", peer.MachineName, StringComparison.Ordinal);
    }
}
