using System;

namespace ByteHop.Core.Files;

/// <summary>One entry of a folder listing.</summary>
public sealed record FileEntry(string Name, bool IsDirectory, long Size, DateTimeOffset LastModified);
