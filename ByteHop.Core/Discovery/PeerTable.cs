using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using ByteHop.Core.Sessions;

namespace ByteHop.Core.Discovery;

public enum PeerChangeKind
{
    Found,
    Updated,
    Lost,
}

public sealed record PeerChange(PeerChangeKind Kind, Peer Peer);

/// <summary>
/// The devices currently visible, built from mDNS responses. Entries disappear when their TTL runs
/// out or when a device says goodbye.
/// </summary>
internal sealed class PeerTable
{

    /// <summary>Announcements looked at per packet; each costs a search through the whole packet.</summary>
    internal const int MaxAnnouncementsPerPacket = 16;

    /// <summary>Longest time a device stays without being heard again, whatever lifetime it claims.</summary>
    internal static readonly TimeSpan MaxLifetime = TimeSpan.FromMinutes(75);

    private readonly string _ownId;
    private readonly Dictionary<string, (Peer Peer, DateTimeOffset ExpiresAt)> _peers = new();

    private readonly Func<int> _maxPeers;

    /// <param name="maxPeers">
    /// Most devices kept, asked each time (a setting). Anyone in the network can announce devices, and a flood
    /// must not fill the memory and the list on screen; new devices beyond this are left out until others go.
    /// </param>
    public PeerTable(string ownId, Func<int>? maxPeers = null)
    {
        _ownId = ownId;
        _maxPeers = maxPeers ?? (() => 250);
    }

    public IReadOnlyList<Peer> Peers => _peers.Values.Select(entry => entry.Peer).ToList();

    /// <param name="message">A received mDNS response.</param>
    /// <param name="source">Address the packet came from.</param>
    /// <param name="now">Current time.</param>
    public IReadOnlyList<PeerChange> Apply(DnsMessage message, IPAddress source, DateTimeOffset now)
    {
        var changes = new List<PeerChange>();
        if (!message.IsResponse || !PrivateNetwork.IsPrivate(source))
        {
            return changes;
        }

        foreach (var ptr in message.Records.OfType<PtrRecord>().Where(p => LocalService.IsServiceType(p.Name))
                     .Take(MaxAnnouncementsPerPacket))
        {
            var instance = ptr.Target;
            var txt = message.Records.OfType<TxtRecord>().FirstOrDefault(r => SameName(r.Name, instance));
            var id = txt?.Values.GetValueOrDefault("id") is { Length: > 0 } txtId ? txtId : FirstLabel(instance);
            if (string.Equals(id, _ownId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (ptr.Ttl == 0)
            {
                if (_peers.Remove(id, out var gone))
                {
                    changes.Add(new PeerChange(PeerChangeKind.Lost, gone.Peer));
                }

                continue;
            }

            var srv = message.Records.OfType<SrvRecord>().FirstOrDefault(r => SameName(r.Name, instance));
            if (srv is null || txt is null)
            {
                continue; // incomplete answer; the next query fills it in
            }

            var addresses = message.Records.OfType<ARecord>()
                .Where(a => SameName(a.Name, srv.Target))
                .Select(a => a.Address)
                .ToList();
            var address = ChooseAddress(addresses, source);
            if (address is null)
            {
                continue;
            }

            var peer = new Peer(
                id,
                txt.Values.GetValueOrDefault("name") ?? id,
                txt.Values.GetValueOrDefault("machine") ?? string.Empty,
                address,
                srv.Port,
                txt.Values.GetValueOrDefault("os") ?? string.Empty);
            var lifetime = TimeSpan.FromSeconds(Math.Min(ptr.Ttl, srv.Ttl));
            var expiresAt = now + (lifetime < MaxLifetime ? lifetime : MaxLifetime);

            if (_peers.TryGetValue(id, out var known))
            {
                _peers[id] = (peer, expiresAt);
                if (known.Peer != peer)
                {
                    changes.Add(new PeerChange(PeerChangeKind.Updated, peer));
                }
            }
            else if (_peers.Count < _maxPeers())
            {
                _peers[id] = (peer, expiresAt);
                changes.Add(new PeerChange(PeerChangeKind.Found, peer));
            }
        }

        return changes;
    }

    /// <summary>Removes devices that were not heard from in time.</summary>
    public IReadOnlyList<PeerChange> Expire(DateTimeOffset now)
    {
        var expired = _peers.Where(entry => entry.Value.ExpiresAt <= now).ToList();
        foreach (var entry in expired)
        {
            _peers.Remove(entry.Key);
        }

        return expired.Select(entry => new PeerChange(PeerChangeKind.Lost, entry.Value.Peer)).ToList();
    }

    /// <summary>
    /// The sender's own address is reachable for sure, so it wins if it was announced. Otherwise the
    /// first private announced address, and as a last resort the private sender address.
    /// </summary>
    internal static IPAddress? ChooseAddress(IReadOnlyList<IPAddress> announced, IPAddress source)
    {
        var mappedSource = source.IsIPv4MappedToIPv6 ? source.MapToIPv4() : source;
        if (announced.Contains(mappedSource))
        {
            return mappedSource;
        }

        return announced.FirstOrDefault(PrivateNetwork.IsPrivate)
               ?? (PrivateNetwork.IsPrivate(mappedSource) ? mappedSource : null);
    }

    private static bool SameName(string a, string b) =>
        string.Equals(a.TrimEnd('.'), b.TrimEnd('.'), StringComparison.OrdinalIgnoreCase);

    private static string FirstLabel(string name)
    {
        var dot = name.IndexOf('.');
        return dot < 0 ? name : name[..dot];
    }
}
