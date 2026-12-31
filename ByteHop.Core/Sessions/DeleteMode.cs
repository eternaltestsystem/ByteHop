using System;

namespace ByteHop.Core.Sessions;

/// <summary>
/// The delete mode of the device whose files would be deleted. That device keeps the clock and
/// applies its own duration. It only matters when another device deletes.
/// </summary>
public sealed class DeleteMode
{
    private readonly TimeProvider _time;
    private DateTimeOffset? _expiresAt;

    public DeleteMode(TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
    }

    public bool IsActive => Remaining > TimeSpan.Zero;

    /// <summary>Time left, shown in the banner on both devices; zero when off.</summary>
    public TimeSpan Remaining
    {
        get
        {
            if (_expiresAt is not { } expiresAt)
            {
                return TimeSpan.Zero;
            }

            var left = expiresAt - _time.GetUtcNow();
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }
    }

    /// <summary>
    /// Switches delete mode on. Call only after this device's user has agreed to it.
    /// </summary>
    public void Activate(TimeSpan duration)
    {
        _expiresAt = _time.GetUtcNow() + duration;
    }

    public void Deactivate()
    {
        _expiresAt = null;
    }
}
