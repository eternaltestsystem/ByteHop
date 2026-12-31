using System.Threading.Tasks;

namespace ByteHop.Core.Files;

/// <summary>
/// Lets the user choose a folder. The user interface provides the implementation, so the core
/// library does not depend on Avalonia.
/// </summary>
public interface IFolderPicker
{
    /// <returns>The chosen folder, or <c>null</c> if the user cancelled.</returns>
    Task<FileRef?> PickFolderAsync();
}
