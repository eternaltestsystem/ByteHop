namespace ByteHop.Core.Files;

public enum StorageRootKind
{
    /// <summary>The user's home folder on a computer.</summary>
    Home,

    /// <summary>The phone's internal shared storage.</summary>
    Internal,

    /// <summary>An SD card or USB drive on the phone.</summary>
    Removable,
}

/// <summary>A place to start browsing this device's own folders.</summary>
public sealed record StorageRoot(StorageRootKind Kind, FileRef Root);
