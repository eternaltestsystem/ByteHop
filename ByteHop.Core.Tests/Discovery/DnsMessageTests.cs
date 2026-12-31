using System;
using System.Linq;
using System.Net;
using ByteHop.Core.Discovery;
using Xunit;

namespace ByteHop.Core.Tests.Discovery;

public class DnsMessageTests
{
    private static readonly LocalService Self = new("a1b2c3d4e5f6", "BlueFoxRiver", "DESKTOP-1", 47813, "Windows");

    [Fact]
    public void Announcement_survives_a_round_trip()
    {
        var message = new DnsMessage { IsResponse = true };
        message.Records.AddRange(Self.ToRecords([IPAddress.Parse("192.168.1.20")], 60));

        var parsed = DnsMessage.Parse(message.ToBytes());

        Assert.True(parsed.IsResponse);
        var ptr = Assert.Single(parsed.Records.OfType<PtrRecord>());
        Assert.Equal(LocalService.ServiceType, ptr.Name);
        Assert.Equal(Self.InstanceName, ptr.Target);
        Assert.False(ptr.CacheFlush);

        var srv = Assert.Single(parsed.Records.OfType<SrvRecord>());
        Assert.Equal(47813, srv.Port);
        Assert.Equal(Self.HostName, srv.Target);
        Assert.True(srv.CacheFlush);

        var txt = Assert.Single(parsed.Records.OfType<TxtRecord>());
        Assert.Equal("BlueFoxRiver", txt.Values["name"]);
        Assert.Equal("DESKTOP-1", txt.Values["machine"]);
        Assert.Equal("a1b2c3d4e5f6", txt.Values["id"]);
        Assert.Equal("Windows", txt.Values["os"]);

        var a = Assert.Single(parsed.Records.OfType<ARecord>());
        Assert.Equal(IPAddress.Parse("192.168.1.20"), a.Address);
        Assert.Equal(60u, a.Ttl);
    }

    [Fact]
    public void Query_survives_a_round_trip()
    {
        var query = new DnsMessage { Questions = { new DnsQuestion(LocalService.ServiceType, DnsType.Ptr) } };

        var parsed = DnsMessage.Parse(query.ToBytes());

        Assert.False(parsed.IsResponse);
        var question = Assert.Single(parsed.Questions);
        Assert.Equal(LocalService.ServiceType, question.Name);
        Assert.Equal(DnsType.Ptr, question.Type);
    }

    [Fact]
    public void Compressed_names_from_other_responders_are_read()
    {
        // Response with one PTR record whose name points back to the question name (offset 12).
        byte[] packet =
        [
            0x00, 0x00, 0x84, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00,
            // question: _bytehop._tcp.local PTR IN
            8, .. "_bytehop"u8, 4, .. "_tcp"u8, 5, .. "local"u8, 0, 0x00, 0x0C, 0x00, 0x01,
            // answer: name = pointer to 12, PTR, IN, TTL 120
            0xC0, 0x0C, 0x00, 0x0C, 0x00, 0x01, 0x00, 0x00, 0x00, 0x78,
            // rdata: "abc" + pointer to 12  -> abc._bytehop._tcp.local
            0x00, 0x06, 3, .. "abc"u8, 0xC0, 0x0C,
        ];

        var parsed = DnsMessage.Parse(packet);

        var ptr = Assert.Single(parsed.Records.OfType<PtrRecord>());
        Assert.Equal("_bytehop._tcp.local", ptr.Name);
        Assert.Equal("abc._bytehop._tcp.local", ptr.Target);
        Assert.Equal(120u, ptr.Ttl);
    }

    [Fact]
    public void Unknown_record_types_are_skipped()
    {
        byte[] packet =
        [
            0x00, 0x00, 0x84, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00,
            1, (byte)'x', 0, 0x00, 0x1C, 0x00, 0x01, 0x00, 0x00, 0x00, 0x78, 0x00, 0x10,
            0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, // AAAA ::1
        ];

        var parsed = DnsMessage.Parse(packet);

        Assert.Empty(parsed.Records);
    }

    [Theory]
    [InlineData(new byte[] { 0x00, 0x00 })]
    [InlineData(new byte[] { 0, 0, 0x84, 0, 0, 1, 0, 0, 0, 0, 0, 0, 5, (byte)'a' })]
    [InlineData(new byte[] { 0, 0, 0x84, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0xC0, 0x0C, 0, 12, 0, 1 })]
    public void Broken_packets_are_rejected(byte[] packet)
    {
        Assert.Throws<FormatException>(() => DnsMessage.Parse(packet));
    }
}
