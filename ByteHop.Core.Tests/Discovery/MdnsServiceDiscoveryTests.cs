using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ByteHop.Core.Discovery;
using Xunit;

namespace ByteHop.Core.Tests.Discovery;

/// <summary>Uses the real network stack: two instances on this computer must find each other.</summary>
public class MdnsServiceDiscoveryTests
{
    [Fact]
    public async Task Two_devices_on_this_computer_find_each_other()
    {
        Assert.SkipWhen(PrivateNetwork.LocalIPv4Addresses().Count == 0,
            "No network interface with a private address.");

        var pc = new LocalService("pc" + Guid.NewGuid().ToString("N")[..10], "BlueFoxRiver", "DESKTOP-1", 47813);
        var phone = new LocalService("ph" + Guid.NewGuid().ToString("N")[..10], "RedOwlLake", "Pixel 8", 47814);

        await using var pcDiscovery = new MdnsServiceDiscovery(pc);
        await using var phoneDiscovery = new MdnsServiceDiscovery(phone);
        await pcDiscovery.StartAsync(TestContext.Current.CancellationToken);
        await phoneDiscovery.StartAsync(TestContext.Current.CancellationToken);

        var timeout = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < timeout
               && (pcDiscovery.Peers.All(p => p.Id != phone.Id) || phoneDiscovery.Peers.All(p => p.Id != pc.Id)))
        {
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        var seenByPc = Assert.Single(pcDiscovery.Peers, p => p.Id == phone.Id);
        Assert.Equal("RedOwlLake", seenByPc.Name);
        Assert.Equal(47814, seenByPc.Port);
        Assert.Contains(phoneDiscovery.Peers, p => p.Id == pc.Id && p.Name == "BlueFoxRiver");
    }

    [Fact]
    public async Task A_device_that_leaves_is_removed_from_the_list()
    {
        Assert.SkipWhen(PrivateNetwork.LocalIPv4Addresses().Count == 0,
            "No network interface with a private address.");

        var pc = new LocalService("pc" + Guid.NewGuid().ToString("N")[..10], "BlueFoxRiver", "DESKTOP-1", 47813);
        var phone = new LocalService("ph" + Guid.NewGuid().ToString("N")[..10], "RedOwlLake", "Pixel 8", 47814);

        await using var pcDiscovery = new MdnsServiceDiscovery(pc);
        var phoneDiscovery = new MdnsServiceDiscovery(phone);
        var lost = new TaskCompletionSource<PeerChange>(TaskCreationOptions.RunContinuationsAsynchronously);
        pcDiscovery.PeerChanged += (_, change) =>
        {
            if (change.Kind == PeerChangeKind.Lost && change.Peer.Id == phone.Id)
            {
                lost.TrySetResult(change);
            }
        };

        await pcDiscovery.StartAsync(TestContext.Current.CancellationToken);
        await phoneDiscovery.StartAsync(TestContext.Current.CancellationToken);
        var timeout = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < timeout && pcDiscovery.Peers.All(p => p.Id != phone.Id))
        {
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        Assert.Contains(pcDiscovery.Peers, p => p.Id == phone.Id);

        await phoneDiscovery.DisposeAsync(); // sends goodbye
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await lost.Task.WaitAsync(cancel.Token);

        Assert.DoesNotContain(pcDiscovery.Peers, p => p.Id == phone.Id);
    }
}
