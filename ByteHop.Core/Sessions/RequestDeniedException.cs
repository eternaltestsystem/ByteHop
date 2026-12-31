using System;

namespace ByteHop.Core.Sessions;

/// <summary>Why the device that owns the files refused a request.</summary>
public enum DenialReason
{
    PushNotAllowed,
    DeleteNotAllowed,
    DeleteModeInactive,
    ProtectedPath,
    OutsideShare,
    ShareRoot,
    RejectedByUser,
    NoAnswer,
    Busy,

    /// <summary>The code ran out after two minutes.</summary>
    Expired,

    /// <summary>Three wrong codes: this device is locked out for a short while.</summary>
    Locked,

    /// <summary>The chosen view mode hides this device's shares from the other one.</summary>
    SharesHidden,

    /// <summary>The share or folder does not exist (any more) or cannot be read.</summary>
    NotFound,

    /// <summary>The file arrived different from how it left: the SHA-256 values do not match.</summary>
    Corrupted,

    /// <summary>The source file changed while it was being sent.</summary>
    ChangedDuringTransfer,

    /// <summary>The user of the other device stopped the transfer there.</summary>
    CancelledByOther,
}

/// <summary>Thrown when the device that owns the files refuses a request.</summary>
public sealed class RequestDeniedException : Exception
{
    public RequestDeniedException(DenialReason reason, string? detail = null)
        : base(detail is null ? reason.ToString() : $"{reason}: {detail}")
    {
        Reason = reason;
    }

    public DenialReason Reason { get; }
}
