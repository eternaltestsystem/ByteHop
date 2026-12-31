using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using ByteHop.Core.Files;
using ByteHop.Localization;

namespace ByteHop.Services;

/// <summary>The system's folder dialog, via Avalonia.</summary>
public sealed class AvaloniaFolderPicker : IFolderPicker
{
    private readonly Func<TopLevel?> _topLevel;

    /// <param name="topLevel">Returns the window or view the dialog belongs to.</param>
    public AvaloniaFolderPicker(Func<TopLevel?> topLevel)
    {
        _topLevel = topLevel;
    }

    public async Task<FileRef?> PickFolderAsync()
    {
        var storage = _topLevel()?.StorageProvider;
        if (storage is null || !storage.CanPickFolder)
        {
            return null;
        }

        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = Loc.T("Ordner freigeben"),
            AllowMultiple = false,
        });

        // On Android without "all files access" the dialog returns a content URI without a path.
        var path = folders.FirstOrDefault()?.TryGetLocalPath();
        return path is null ? null : new FileRef(path);
    }
}
