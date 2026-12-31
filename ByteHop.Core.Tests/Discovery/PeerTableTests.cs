using System;
using System.Net;
using ByteHop.Core.Discovery;
using Xunit;

namespace ByteHop.Core.Tests.Discovery;

public class PeerTableTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
    private static readonly IPAddress PhoneAddress = IPAddress.Parse("192.168.1.42");
    private static readonly LocalService Phone = new("phone0000001", "RedOwlLake", "Pixel 8", 47813, "Android");

    private static DnsMessage Announcement(LocalService service, uint ttl, params IPAddress[] addresses)
    {
        var message = new DnsMessage { IsResponse = true };
        message.Records.AddRange(service.ToRecords(addresses, ttl));
        return message;
    }

    [Fact]
    public void A_new_device_is_found()
    {
        var table = new PeerTable("pc0000000001");

        var changes = table.Apply(Announcement(Phone, 60, PhoneAddress), PhoneAddress, Now);

        var change = Assert.Single(changes);
        Assert.Equal(PeerChangeKind.Found, change.Kind);
        Assert.Equal("phone0000001", change.Peer.Id);
        Assert.Equal("RedOwlLake", change.Peer.Name);
        Assert.Equal("Pixel 8", change.Peer.MachineName);
        Assert.Equal(PhoneAddress, change.Peer.Address);
        Assert.Equal(47813, change.Peer.Port);
        Assert.Equal("Android", change.Peer.Platform);
    }

    [Fact]
    public void Repeated_announcements_change_nothing_but_a_new_name_is_an_update()
    {
        var table = new PeerTable("pc0000000001");
        table.Apply(Announcement(Phone, 60, PhoneAddress), PhoneAddress, Now);

        Assert.Empty(table.Apply(Announcement(Phone, 60, PhoneAddress), PhoneAddress, Now));

        var renamed = Phone with { Name = "Bruders Handy" };
        var change = Assert.Single(table.Apply(Announcement(renamed, 60, PhoneAddress), PhoneAddress, Now));
        Assert.Equal(PeerChangeKind.Updated, change.Kind);
        Assert.Equal("Bruders Handy", change.Peer.Name);
    }

    [Fact]
    public void Goodbye_removes_the_device_at_once()
    {
        var table = new PeerTable("pc0000000001");
        table.Apply(Announcement(Phone, 60, PhoneAddress), PhoneAddress, Now);

        var change = Assert.Single(table.Apply(Announcement(Phone, 0, PhoneAddress), PhoneAddress, Now));

        Assert.Equal(PeerChangeKind.Lost, change.Kind);
        Assert.Empty(table.Peers);
    }

    [Fact]
    public void A_device_that_stops_answering_expires()
    {
        var table = new PeerTable("pc0000000001");
        table.Apply(Announcement(Phone, 60, PhoneAddress), PhoneAddress, Now);

        Assert.Empty(table.Expire(Now.AddSeconds(59)));
        var change = Assert.Single(table.Expire(Now.AddSeconds(60)));

        Assert.Equal(PeerChangeKind.Lost, change.Kind);
    }

    [Fact]
    public void The_own_announcement_is_ignored()
    {
        var table = new PeerTable(Phone.Id);

        Assert.Empty(table.Apply(Announcement(Phone, 60, PhoneAddress), PhoneAddress, Now));
    }

    [Fact]
    public void Packets_from_outside_the_private_network_are_ignored()
    {
        var table = new PeerTable("pc0000000001");
        var publicAddress = IPAddress.Parse("8.8.8.8");

        Assert.Empty(table.Apply(Announcement(Phone, 60, publicAddress), publicAddress, Now));
    }

    [Fact]
    public void The_sender_address_wins_among_several_announced_addresses()
    {
        var announced = new[] { IPAddress.Parse("10.0.0.5"), PhoneAddress };

        Assert.Equal(PhoneAddress, PeerTable.ChooseAddress(announced, PhoneAddress));
        Assert.Equal(IPAddress.Parse("10.0.0.5"), PeerTable.ChooseAddress(announced, IPAddress.Parse("192.168.7.7")));
        Assert.Null(PeerTable.ChooseAddress([IPAddress.Parse("8.8.4.4")], IPAddress.Parse("8.8.8.8")));
    }

    [Fact]
    public void Incomplete_answers_are_skipped()
    {
        var table = new PeerTable("pc0000000001");
        var message = new DnsMessage { IsResponse = true };
        message.Records.Add(new PtrRecord(LocalService.ServiceType, 60, Phone.InstanceName));

        Assert.Empty(table.Apply(message, PhoneAddress, Now));
    }

    [Fact]
    public void A_flood_of_announcements_is_kept_within_limits()
    {
        var table = new PeerTable("pc0000000001", () => 20);
        var flood = new DnsMessage { IsResponse = true };
        for (var i = 0; i < 40; i++)
        {
            flood.Records.AddRange((Phone with { Id = $"fake{i:D8}", Name = $"Fake{i}" }).ToRecords([PhoneAddress], 60));
        }

        Assert.Equal(PeerTable.MaxAnnouncementsPerPacket, table.Apply(flood, PhoneAddress, Now).Count);

        for (var i = 0; i < 200; i++)
        {
            table.Apply(Announcement(Phone with { Id = $"more{i:D8}" }, 60, PhoneAddress), PhoneAddress, Now);
        }

        Assert.Equal(20, table.Peers.Count);
    }

    [Fact]
    public void A_device_claiming_to_live_for_years_is_forgotten_when_no_longer_heard()
    {
        var table = new PeerTable("pc0000000001");
        table.Apply(Announcement(Phone, uint.MaxValue, PhoneAddress), PhoneAddress, Now);

        var lost = Assert.Single(table.Expire(Now + PeerTable.MaxLifetime));

        Assert.Equal(PeerChangeKind.Lost, lost.Kind);
    }
}
