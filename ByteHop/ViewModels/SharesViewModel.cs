using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ByteHop.Core.Devices;
using ByteHop.Core.Files;
using ByteHop.Core.Settings;
using ByteHop.Localization;

namespace ByteHop.ViewModels;

/// <summary>
/// A shared folder in the list: its name, where it is (internal storage, SD card, drive) and the path
/// in that place. On phones the full path alone was cut off right where the folder's name is.
/// </summary>
public sealed class ShareItemViewModel
{
    public ShareItemViewModel(string path, bool isProtected, IReadOnlyList<StorageRoot> roots)
    {
        Path = path;
        IsProtected = isProtected;
        var trimmed = System.IO.Path.TrimEndingDirectorySeparator(path);
        var root = roots
            .Where(r => IsSameOrUnder(trimmed, System.IO.Path.TrimEndingDirectorySeparator(r.Root.Path)))
            .MaxBy(r => r.Root.Path.Length);

        string? relative = null;
        if (root is not null)
        {
            var rootPath = System.IO.Path.TrimEndingDirectorySeparator(root.Root.Path);
            (Place, IsRemovable) = root.Kind switch
            {
                StorageRootKind.Internal => (Loc.T("Interner Speicher"), false),
                StorageRootKind.Removable => (Loc.T("SD-Karte"), true),
                _ => (Loc.T("Benutzerordner"), false),
            };
            relative = trimmed.Length > rootPath.Length ? trimmed[(rootPath.Length + 1)..] : null;
        }
        else
        {
            var drive = System.IO.Path.GetPathRoot(trimmed) ?? string.Empty;
            Place = OperatingSystem.IsWindows() && drive.Length >= 2 ? Loc.F("Laufwerk {0}", drive[..2]) : Loc.T("Dieser Rechner");
            relative = trimmed.Length > drive.Length ? trimmed[drive.Length..].TrimStart('/', '\\') : null;
        }

        Name = relative is null ? Place : System.IO.Path.GetFileName(trimmed);
        var parents = (relative ?? string.Empty).Split('/', '\\', StringSplitOptions.RemoveEmptyEntries).SkipLast(1).ToList();
        Location = relative is null ? Loc.T("gesamter Speicher")
            : parents.Count > 0 ? Loc.T("in ") + string.Join(" › ", parents)
            : string.Empty;
    }

    /// <summary>The full path, small and wrapping, so phone and SD card can be told apart exactly.</summary>
    public string Path { get; }

    public bool IsProtected { get; }

    /// <summary>The folder's own name, such as "Download".</summary>
    public string Name { get; }

    /// <summary>"Interner Speicher", "SD-Karte", "Benutzerordner" or "Laufwerk D:".</summary>
    public string Place { get; }

    /// <summary>An SD card or USB drive: it can be taken out, the label has its own colour.</summary>
    public bool IsRemovable { get; }

    /// <summary>Where in <see cref="Place"/> the folder is, such as "in DCIM"; empty directly at its top.</summary>
    public string Location { get; }

    public bool HasLocation => Location.Length > 0;

    private static bool IsSameOrUnder(string path, string root)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(path, root, comparison)
               || path.StartsWith(root + System.IO.Path.DirectorySeparatorChar, comparison)
               || (root.EndsWith(System.IO.Path.DirectorySeparatorChar) && path.StartsWith(root, comparison));
    }
}

/// <summary>
/// The shared folders. None by default; a share always includes its subfolders, and the highest shared
/// folder wins.
/// </summary>
public sealed partial class SharesViewModel : ViewModelBase
{
    private readonly Device _device;
    private readonly SettingsStore _store;
    private readonly MainViewModel _main;

    public SharesViewModel(Device device, SettingsStore store, MainViewModel main)
    {
        _device = device;
        _store = store;
        _main = main;
        device.StorageAccessChanged += (_, _) => OnPropertyChanged(nameof(StorageAccessMissing));
        Shares.CollectionChanged += (_, _) => OnPropertyChanged(nameof(IsEmpty));
        foreach (var path in device.Settings.SharedFolders)
        {
            Shares.Add(CreateItem(path));
        }
    }

    public ObservableCollection<ShareItemViewModel> Shares { get; } = new();

    /// <summary>After a change of language: builds the items again, whose places are put together once.</summary>
    public void RefreshTexts()
    {
        var paths = Shares.Select(item => item.Path).ToList();
        Shares.Clear();
        foreach (var path in paths)
        {
            Shares.Add(CreateItem(path));
        }
    }

    public bool IsEmpty => Shares.Count == 0;

    /// <summary>A folder waiting for confirmation because it holds personal data such as browser profiles.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWarning), nameof(WarningTitle))]
    public partial string? PendingSensitiveFolder { get; set; }

    public bool HasWarning => PendingSensitiveFolder is not null;

    public string WarningTitle => Loc.F("{0} enthält deinen Benutzerordner", PendingSensitiveFolder);

    [ObservableProperty] public partial string? Message { get; set; }

    /// <summary>Android without "all files access": folders can neither be listed nor receive files.</summary>
    public bool StorageAccessMissing => !_device.HasStorageAccess;

    [RelayCommand]
    private void RequestAccess() => _device.RequestStorageAccess();

    [RelayCommand]
    private async Task Add()
    {
        Message = null;
        if (_device.UsesOwnFolderBrowser)
        {
            // The system dialog on Android offers neither the top level nor Download.
            if (!_device.HasStorageAccess)
            {
                _main.ShowDialog(new StorageAccessViewModel(_device, _main));
                return;
            }

            _main.ShowDialog(new FolderBrowserViewModel(_device, _main, AddChosen));
            return;
        }

        Share? share;
        try
        {
            share = await _device.PickFolderAsync();
        }
        catch (InvalidOperationException)
        {
            Message = Loc.T("Auf diesem Gerät gibt es noch keine Ordnerauswahl.");
            return;
        }

        if (share is null)
        {
            return;
        }

        AddChosen(share.Root.Path);
    }

    /// <summary>Checks a chosen folder and shares it, or explains why not.</summary>
    private void AddChosen(string path)
    {
        var coveredBy = Shares.FirstOrDefault(item => _device.IsSameOrUnder(new FileRef(path), new FileRef(item.Path)));
        if (coveredBy is not null)
        {
            Message = Loc.F("{0} ist schon in der Freigabe {1} enthalten.", path, coveredBy.Path);
            return;
        }

        if (ContainsUserProfile(path))
        {
            PendingSensitiveFolder = path;
            return;
        }

        AddShare(path);
    }

    [RelayCommand]
    private void ConfirmSensitive()
    {
        if (PendingSensitiveFolder is { } path)
        {
            AddShare(path);
        }

        PendingSensitiveFolder = null;
    }

    [RelayCommand]
    private async Task ChooseOther()
    {
        PendingSensitiveFolder = null;
        await Add();
    }

    [RelayCommand]
    private void Remove(ShareItemViewModel item)
    {
        Shares.Remove(item);
        Save();
    }

    private void AddShare(string path)
    {
        // The highest shared folder wins: shares inside the new one become part of it.
        foreach (var inner in Shares.Where(item => _device.IsSameOrUnder(new FileRef(item.Path), new FileRef(path))).ToList())
        {
            Shares.Remove(inner);
        }

        Shares.Add(CreateItem(path));
        Save();
    }

    private ShareItemViewModel CreateItem(string path) =>
        new(path, _device.IsReadOnlyFolder(new FileRef(path)), _device.StorageRoots);

    private bool ContainsUserProfile(string path)
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrEmpty(profile) || OperatingSystem.IsAndroid())
        {
            return false;
        }

        return _device.IsSameOrUnder(_device.NormalizePath(new FileRef(profile)), new FileRef(path));
    }

    private void Save()
    {
        _device.Settings.SharedFolders = Shares.Select(item => item.Path).ToList();
        _store.Save(_device.Settings);
        _ = _device.PublishSharesAsync();
    }
}
