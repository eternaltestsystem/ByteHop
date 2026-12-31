using System;
using ByteHop.Core.Sessions;
using Xunit;

namespace ByteHop.Core.Tests.Sessions;

/// <summary>The speed shown while a transfer runs.</summary>
public class TransferSpeedTests
{
    private const long MB = 1024 * 1024;

    private static TimeSpan Seconds(double value) => TimeSpan.FromSeconds(value);

    [Fact]
    public void Nothing_is_shown_before_a_second_is_measured()
    {
        var speed = new TransferSpeed();

        Assert.Null(speed.Add(Seconds(0), 0));
        Assert.Null(speed.Add(Seconds(0.5), 4 * MB));
    }

    [Fact]
    public void The_speed_is_what_crossed_the_network_per_second()
    {
        var speed = new TransferSpeed();
        speed.Add(Seconds(0), 0);
        speed.Add(Seconds(1), 20 * MB);

        Assert.Equal(20d * MB, speed.Add(Seconds(2), 40 * MB));
    }

    [Fact]
    public void Only_the_last_seconds_count()
    {
        var speed = new TransferSpeed();
        for (var second = 0; second <= 10; second++)
        {
            speed.Add(Seconds(second), second * 100 * MB); // fast by cable at first
        }

        double? now = null;
        for (var second = 11; second <= 14; second++)
        {
            now = speed.Add(Seconds(second), 1000 * MB + (second - 10) * 10 * MB); // then slow
        }

        Assert.Equal(10d * MB, now);
    }
}
