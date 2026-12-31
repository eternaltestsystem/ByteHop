using System;
using System.Net.Sockets;
using ByteHop.Core.Discovery;
using Xunit;

namespace ByteHop.Core.Tests.Discovery;

public class NetworkStartExceptionTests
{
    [Fact]
    public void A_socket_error_is_reported_with_its_step_and_error_number()
    {
        var error = Assert.Throws<NetworkStartException>(() =>
            NetworkStartException.Run(NetworkStep.Bind, () => throw new SocketException((int)SocketError.AccessDenied)));

        Assert.Equal(NetworkStep.Bind, error.Step);
        Assert.Equal(SocketError.AccessDenied, error.SocketError);
        Assert.IsType<SocketException>(error.InnerException);
        Assert.Equal(((SocketException)error.InnerException!).NativeErrorCode, error.NativeErrorCode);
    }

    [Fact]
    public void Other_errors_pass_unchanged()
    {
        Assert.Throws<InvalidOperationException>(() =>
            NetworkStartException.Run(NetworkStep.Listen, () => throw new InvalidOperationException()));
    }
}
