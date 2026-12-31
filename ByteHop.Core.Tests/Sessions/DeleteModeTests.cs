using System;
using ByteHop.Core.Sessions;
using Xunit;

namespace ByteHop.Core.Tests.Sessions;

public class DeleteModeTests
{
    [Fact]
    public void Delete_mode_is_off_until_activated()
    {
        var mode = new DeleteMode(new ManualTime());

        Assert.False(mode.IsActive);
        Assert.Equal(TimeSpan.Zero, mode.Remaining);
    }

    [Fact]
    public void Remaining_time_counts_down_and_ends()
    {
        var time = new ManualTime();
        var mode = new DeleteMode(time);

        mode.Activate(TimeSpan.FromMinutes(5));
        time.Advance(TimeSpan.FromSeconds(28));

        Assert.True(mode.IsActive);
        Assert.Equal(TimeSpan.FromSeconds(272), mode.Remaining); // "noch 4:32"

        time.Advance(TimeSpan.FromSeconds(272));
        Assert.False(mode.IsActive);
    }

    [Fact]
    public void Deactivate_ends_delete_mode_at_once()
    {
        var mode = new DeleteMode(new ManualTime());
        mode.Activate(TimeSpan.FromMinutes(5));

        mode.Deactivate();

        Assert.False(mode.IsActive);
    }
}
