using System;
using System.Net.Sockets;

namespace ByteHop.Core.Discovery;

/// <summary>The step of starting the network that failed, so a report says where it broke.</summary>
public enum NetworkStep
{
    /// <summary>Opening the TCP port that takes connection requests.</summary>
    Listen,

    /// <summary>Creating the UDP socket for device discovery.</summary>
    OpenSocket,

    /// <summary>Binding the UDP socket to the mDNS port.</summary>
    Bind,

    /// <summary>Joining the mDNS multicast group.</summary>
    JoinGroup,

    /// <summary>Sending the first announcement.</summary>
    Announce,
}

/// <summary>Starting the network failed at <see cref="Step"/>; the cause is the inner socket error.</summary>
public sealed class NetworkStartException(NetworkStep step, SocketException inner)
    : Exception($"{step} failed: {inner.Message}", inner)
{
    public NetworkStep Step { get; } = step;

    public SocketError SocketError { get; } = inner.SocketErrorCode;

    /// <summary>The operating system's error number, for example 13 for "permission denied" on Linux.</summary>
    public int NativeErrorCode { get; } = inner.NativeErrorCode;

    public static void Run(NetworkStep step, Action action)
    {
        try
        {
            action();
        }
        catch (SocketException e)
        {
            throw new NetworkStartException(step, e);
        }
    }
}
