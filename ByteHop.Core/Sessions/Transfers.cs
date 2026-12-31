using System;
using System.Threading.Tasks;

namespace ByteHop.Core.Sessions;

public enum ConflictAction
{
    /// <summary>The existing file is replaced.</summary>
    Overwrite,

    /// <summary>This file is not transferred.</summary>
    Skip,

    /// <summary>The new file gets a free name such as "IMG_2041 (2).jpg".</summary>
    KeepBoth,
}

/// <summary>The choice for one existing name; with <see cref="ApplyToAll"/> it holds for the rest of the transfer.</summary>
public sealed record ConflictDecision(ConflictAction Action, bool ApplyToAll);

/// <summary>A file of a transfer whose name exists at the target already.</summary>
/// <param name="Name">File name.</param>
/// <param name="Folder">Folder at the target, relative to the chosen folder; empty for the folder itself.</param>
public sealed record ConflictInfo(string Name, string Folder, long ExistingSize, DateTimeOffset ExistingModified,
    long IncomingSize, DateTimeOffset IncomingModified);

/// <summary>Asks the user how to treat an existing name; <c>null</c> cancels the transfer.</summary>
public delegate Task<ConflictDecision?> ConflictResolver(ConflictInfo conflict);

/// <summary>Where a transfer stands.</summary>
/// <param name="TotalDone">Includes skipped files and parts that arrived before a break.</param>
/// <param name="Moved">Bytes that crossed the network in this run, for <see cref="TransferSpeed"/>.</param>
public sealed record TransferProgress(string FileName, int FileNumber, int FileCount, long FileDone, long FileSize,
    long TotalDone, long TotalSize, long Moved = 0);

public enum ServedTransferState
{
    /// <summary>Files are under way.</summary>
    Running,

    /// <summary>Every file arrived and passed the check.</summary>
    Completed,

    /// <summary>Stopped before that: cancelled on either side, refused, or the connection went.</summary>
    Ended,
}

/// <summary>
/// A transfer the other device runs with this one: it fetches files from here or sends files here. The device
/// that started it shows <see cref="TransferProgress"/>; this is what the other one shows.
/// </summary>
/// <param name="Id">Stays the same for all reports of one transfer.</param>
/// <param name="Receiving">The files come to this device; otherwise they leave it.</param>
/// <param name="FileName">The file under way; when completed, the last file that arrived.</param>
/// <param name="FilesDone">Files that arrived and passed the check.</param>
/// <param name="Moved">Bytes that crossed the network, for <see cref="TransferSpeed"/>.</param>
public sealed record ServedTransfer(string Id, string PeerName, bool Receiving, ServedTransferState State, string FileName,
    int FileNumber, int FileCount, long FileDone, long FileSize, int FilesDone, long Moved);

/// <summary>Outcome of a finished transfer.</summary>
public sealed record TransferSummary(int Transferred, int Skipped);
