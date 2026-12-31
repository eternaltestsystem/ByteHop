namespace ByteHop.Core.Files;

/// <summary>
/// A shared folder. It always includes all subfolders and files; the highest shared folder wins.
/// </summary>
public sealed record Share(string Id, string Name, FileRef Root);
