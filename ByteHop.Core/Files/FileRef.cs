namespace ByteHop.Core.Files;

/// <summary>
/// Addresses a file or folder on the device that owns it. Desktop and Android use plain paths;
/// a later iPhone implementation can put a bookmark or URI into <see cref="Path"/> instead.
/// </summary>
public sealed record FileRef(string Path)
{
    /// <summary>The last part of the path: the file or folder name.</summary>
    public string Name => System.IO.Path.GetFileName(Path.TrimEnd('/', '\\'));

    public override string ToString() => Path;
}
