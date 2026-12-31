using ByteHop.Core.Discovery;
using Xunit;

namespace ByteHop.Core.Tests.Discovery;

public class ManualAddressTests
{
    [Theory]
    [InlineData("192.168.178.23", "192.168.178.23", 47813)]
    [InlineData("  10.0.0.2 ", "10.0.0.2", 47813)]
    [InlineData("192.168.178.23:47814", "192.168.178.23", 47814)]
    [InlineData("[fe80::1]:5000", "fe80::1", 5000)]
    public void A_local_address_is_read_with_or_without_port(string text, string address, int port)
    {
        Assert.Equal(ManualAddressResult.Valid, ManualAddress.TryParse(text, 47813, out var endpoint));
        Assert.Equal(address, endpoint.Address.ToString());
        Assert.Equal(port, endpoint.Port);
    }

    [Theory]
    [InlineData("")]
    [InlineData("hallo")]
    [InlineData("192.168.178")]
    [InlineData("192.168.178.300")]
    public void Anything_else_is_not_an_address(string text)
    {
        Assert.Equal(ManualAddressResult.Invalid, ManualAddress.TryParse(text, 47813, out _));
        Assert.Equal(ManualAddressResult.Invalid, ManualAddress.TryParse(null, 47813, out _));
    }

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("100.64.0.1:47813")]
    public void Addresses_outside_the_local_network_are_refused(string text)
    {
        Assert.Equal(ManualAddressResult.NotLocal, ManualAddress.TryParse(text, 47813, out _));
    }
}
