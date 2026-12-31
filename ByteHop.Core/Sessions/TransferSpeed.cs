using System;
using System.Collections.Generic;

namespace ByteHop.Core.Sessions;

/// <summary>
/// Speed of a transfer over the last few seconds. Progress comes once per piece, so the speed is taken over
/// several of them; a single piece would make the number jump.
/// </summary>
public sealed class TransferSpeed
{
    /// <summary>How far back the speed looks.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(3);

    /// <summary>Less than this is too little to say anything.</summary>
    private static readonly TimeSpan MinimumSpan = TimeSpan.FromSeconds(1);

    private readonly List<(TimeSpan At, long Moved)> _samples = [];

    /// <param name="at">Time of the progress report, on any clock that only runs forward.</param>
    /// <param name="moved"><see cref="TransferProgress.Moved"/> of the report.</param>
    /// <returns>Bytes per second, or <c>null</c> while less than a second has been measured.</returns>
    public double? Add(TimeSpan at, long moved)
    {
        _samples.Add((at, moved));
        // Keep one sample at or before the start of the window, so the window is covered in full.
        while (_samples.Count > 2 && at - _samples[1].At >= Window)
        {
            _samples.RemoveAt(0);
        }

        var (startAt, startMoved) = _samples[0];
        var span = at - startAt;
        return span < MinimumSpan ? null : (moved - startMoved) / span.TotalSeconds;
    }
}
