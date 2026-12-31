using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;

namespace ByteHop.Core.Discovery;

internal enum DnsType : ushort
{
    A = 1,
    Ptr = 12,
    Txt = 16,
    Aaaa = 28,
    Srv = 33,
    Any = 255,
}

internal sealed record DnsQuestion(string Name, DnsType Type, bool UnicastResponse = false);

/// <summary>A resource record. <c>CacheFlush</c> marks records that only one host announces.</summary>
internal abstract record DnsRecord(string Name, uint Ttl, bool CacheFlush)
{
    public abstract DnsType Type { get; }
}

internal sealed record PtrRecord(string Name, uint Ttl, string Target) : DnsRecord(Name, Ttl, false)
{
    public override DnsType Type => DnsType.Ptr;
}

internal sealed record SrvRecord(string Name, uint Ttl, ushort Port, string Target) : DnsRecord(Name, Ttl, true)
{
    public override DnsType Type => DnsType.Srv;
}

internal sealed record TxtRecord(string Name, uint Ttl, IReadOnlyDictionary<string, string> Values)
    : DnsRecord(Name, Ttl, true)
{
    public override DnsType Type => DnsType.Txt;
}

internal sealed record ARecord(string Name, uint Ttl, IPAddress Address) : DnsRecord(Name, Ttl, true)
{
    public override DnsType Type => DnsType.A;
}

/// <summary>
/// The small part of the DNS message format (RFC 1035, RFC 6762) that mDNS service discovery needs:
/// questions and PTR, SRV, TXT and A records. Other record types are skipped when reading.
/// </summary>
internal sealed class DnsMessage
{
    private const ushort ClassIn = 1;
    private const ushort TopBit = 0x8000;
    private const ushort ResponseFlags = 0x8400; // response, authoritative
    private const int MaxNameJumps = 32;

    public bool IsResponse { get; init; }

    public List<DnsQuestion> Questions { get; init; } = new();

    /// <summary>All records of the answer, authority and additional sections.</summary>
    public List<DnsRecord> Records { get; init; } = new();

    public byte[] ToBytes()
    {
        using var stream = new MemoryStream();
        WriteUInt16(stream, 0); // mDNS uses id 0
        WriteUInt16(stream, IsResponse ? ResponseFlags : (ushort)0);
        WriteUInt16(stream, (ushort)Questions.Count);
        WriteUInt16(stream, (ushort)Records.Count);
        WriteUInt16(stream, 0);
        WriteUInt16(stream, 0);

        foreach (var question in Questions)
        {
            WriteName(stream, question.Name);
            WriteUInt16(stream, (ushort)question.Type);
            WriteUInt16(stream, (ushort)(ClassIn | (question.UnicastResponse ? TopBit : 0)));
        }

        foreach (var record in Records)
        {
            WriteName(stream, record.Name);
            WriteUInt16(stream, (ushort)record.Type);
            WriteUInt16(stream, (ushort)(ClassIn | (record.CacheFlush ? TopBit : 0)));
            WriteUInt32(stream, record.Ttl);

            var data = RecordData(record);
            WriteUInt16(stream, (ushort)data.Length);
            stream.Write(data);
        }

        return stream.ToArray();
    }

    /// <exception cref="FormatException">The packet is not a valid DNS message.</exception>
    public static DnsMessage Parse(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < 12)
        {
            throw new FormatException("Packet shorter than a DNS header.");
        }

        var flags = BinaryPrimitives.ReadUInt16BigEndian(packet[2..]);
        var questionCount = BinaryPrimitives.ReadUInt16BigEndian(packet[4..]);
        var recordCount = BinaryPrimitives.ReadUInt16BigEndian(packet[6..])
                          + BinaryPrimitives.ReadUInt16BigEndian(packet[8..])
                          + BinaryPrimitives.ReadUInt16BigEndian(packet[10..]);

        var message = new DnsMessage { IsResponse = (flags & TopBit) != 0 };
        var offset = 12;

        for (var i = 0; i < questionCount; i++)
        {
            var name = ReadName(packet, ref offset);
            var type = (DnsType)ReadUInt16(packet, ref offset);
            var questionClass = ReadUInt16(packet, ref offset);
            message.Questions.Add(new DnsQuestion(name, type, (questionClass & TopBit) != 0));
        }

        for (var i = 0; i < recordCount; i++)
        {
            var name = ReadName(packet, ref offset);
            var type = (DnsType)ReadUInt16(packet, ref offset);
            var recordClass = ReadUInt16(packet, ref offset);
            var ttl = ReadUInt32(packet, ref offset);
            var length = ReadUInt16(packet, ref offset);
            if (offset + length > packet.Length)
            {
                throw new FormatException("Record data runs past the end of the packet.");
            }

            var dataStart = offset;
            offset += length;
            var cacheFlush = (recordClass & TopBit) != 0;

            DnsRecord? record = type switch
            {
                DnsType.Ptr => new PtrRecord(name, ttl, ReadNameAt(packet, dataStart)),
                DnsType.Srv when length >= 7 => new SrvRecord(name, ttl,
                    BinaryPrimitives.ReadUInt16BigEndian(packet[(dataStart + 4)..]),
                    ReadNameAt(packet, dataStart + 6)),
                DnsType.Txt => new TxtRecord(name, ttl, ReadTxt(packet.Slice(dataStart, length))),
                DnsType.A when length == 4 => new ARecord(name, ttl, new IPAddress(packet.Slice(dataStart, 4))),
                _ => null,
            };

            if (record is not null)
            {
                message.Records.Add(record with { CacheFlush = cacheFlush });
            }
        }

        return message;
    }

    private static byte[] RecordData(DnsRecord record)
    {
        using var data = new MemoryStream();
        switch (record)
        {
            case PtrRecord ptr:
                WriteName(data, ptr.Target);
                break;
            case SrvRecord srv:
                WriteUInt16(data, 0); // priority
                WriteUInt16(data, 0); // weight
                WriteUInt16(data, srv.Port);
                WriteName(data, srv.Target);
                break;
            case TxtRecord txt:
                if (txt.Values.Count == 0)
                {
                    data.WriteByte(0);
                }

                foreach (var (key, value) in txt.Values)
                {
                    var bytes = Encoding.UTF8.GetBytes($"{key}={value}");
                    if (bytes.Length > 255)
                    {
                        throw new ArgumentException($"TXT entry '{key}' is longer than 255 bytes.");
                    }

                    data.WriteByte((byte)bytes.Length);
                    data.Write(bytes);
                }

                break;
            case ARecord a:
                data.Write(a.Address.MapToIPv4().GetAddressBytes());
                break;
            default:
                throw new NotSupportedException(record.GetType().Name);
        }

        return data.ToArray();
    }

    private static Dictionary<string, string> ReadTxt(ReadOnlySpan<byte> data)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var offset = 0;
        while (offset < data.Length)
        {
            var length = data[offset++];
            if (offset + length > data.Length)
            {
                throw new FormatException("TXT entry runs past the end of the record.");
            }

            var entry = Encoding.UTF8.GetString(data.Slice(offset, length));
            offset += length;
            if (entry.Length == 0)
            {
                continue;
            }

            var separator = entry.IndexOf('=');
            var key = separator < 0 ? entry : entry[..separator];
            values.TryAdd(key, separator < 0 ? string.Empty : entry[(separator + 1)..]);
        }

        return values;
    }

    private static void WriteName(Stream stream, string name)
    {
        foreach (var label in name.TrimEnd('.').Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var bytes = Encoding.UTF8.GetBytes(label);
            if (bytes.Length > 63)
            {
                throw new ArgumentException($"DNS label '{label}' is longer than 63 bytes.");
            }

            stream.WriteByte((byte)bytes.Length);
            stream.Write(bytes);
        }

        stream.WriteByte(0);
    }

    private static string ReadNameAt(ReadOnlySpan<byte> packet, int offset) => ReadName(packet, ref offset);

    /// <summary>Reads a name, following compression pointers.</summary>
    private static string ReadName(ReadOnlySpan<byte> packet, ref int offset)
    {
        var labels = new List<string>();
        var position = offset;
        var jumped = false;
        var jumps = 0;

        while (true)
        {
            if (position >= packet.Length)
            {
                throw new FormatException("Name runs past the end of the packet.");
            }

            var length = packet[position];
            if ((length & 0xC0) == 0xC0)
            {
                if (position + 1 >= packet.Length || ++jumps > MaxNameJumps)
                {
                    throw new FormatException("Invalid name compression.");
                }

                var pointer = ((length & 0x3F) << 8) | packet[position + 1];
                if (!jumped)
                {
                    offset = position + 2;
                    jumped = true;
                }

                position = pointer;
                continue;
            }

            if ((length & 0xC0) != 0)
            {
                throw new FormatException("Unsupported label type.");
            }

            position++;
            if (length == 0)
            {
                break;
            }

            if (position + length > packet.Length)
            {
                throw new FormatException("Label runs past the end of the packet.");
            }

            labels.Add(Encoding.UTF8.GetString(packet.Slice(position, length)));
            position += length;
        }

        if (!jumped)
        {
            offset = position;
        }

        return string.Join('.', labels);
    }

    private static ushort ReadUInt16(ReadOnlySpan<byte> packet, ref int offset)
    {
        if (offset + 2 > packet.Length)
        {
            throw new FormatException("Unexpected end of packet.");
        }

        var value = BinaryPrimitives.ReadUInt16BigEndian(packet[offset..]);
        offset += 2;
        return value;
    }

    private static uint ReadUInt32(ReadOnlySpan<byte> packet, ref int offset)
    {
        if (offset + 4 > packet.Length)
        {
            throw new FormatException("Unexpected end of packet.");
        }

        var value = BinaryPrimitives.ReadUInt32BigEndian(packet[offset..]);
        offset += 4;
        return value;
    }

    private static void WriteUInt16(Stream stream, ushort value)
    {
        Span<byte> buffer = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(buffer, value);
        stream.Write(buffer);
    }

    private static void WriteUInt32(Stream stream, uint value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(buffer, value);
        stream.Write(buffer);
    }
}
