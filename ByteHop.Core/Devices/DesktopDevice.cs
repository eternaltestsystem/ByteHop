using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ByteHop.Core.Files;
using ByteHop.Core.Settings;

namespace ByteHop.Core.Devices;

/// <summary>Base class for computers: plain paths, System.IO and the app's trash in the local data folder.</summary>
public abstract class DesktopDevice : Device
{
    /// <summary>Name of the data folders.</summary>
    private const string AppFolderName = "ByteHop";

    /// <summary>Earlier names of the app, newest first: it was called FileBridge, then FileHop.</summary>
    private static readonly string[] FormerAppFolderNames = ["FileHop", "FileBridge"];

    private readonly string? _dataDirectory;
    private TrashStore? _trash;

    /// <param name="settings">Settings of this device.</param>
    /// <param name="folderPicker">Folder dialog of the user interface.</param>
    /// <param name="time">Clock; tests pass their own.</param>
    /// <param name="dataDirectory">
    /// Folder for settings, log and trash; if null, <see cref="DefaultDataDirectory"/> and
    /// <see cref="DefaultLocalDataDirectory"/> for the trash.
    /// </param>
    protected DesktopDevice(DeviceSettings settings, IFolderPicker? folderPicker = null, TimeProvider? time = null,
        string? dataDirectory = null)
        : base(settings, folderPicker, time)
    {
        _dataDirectory = dataDirectory;
    }

    /// <summary>
    /// <c>%APPDATA%\ByteHop</c> on Windows, <c>~/.config/ByteHop</c> on Linux.
    /// </summary>
    public static string DefaultDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppFolderName);

    public override string DataDirectory => _dataDirectory ?? DefaultDataDirectory;

    /// <summary>Also the default folders: the settings with the device key always lie there.</summary>
    protected override IEnumerable<string> OwnDataFolders =>
    [
        DataDirectory, DefaultDataDirectory, _dataDirectory ?? DefaultLocalDataDirectory, Trash.MainDirectory,
    ];

    public override string MachineName => Environment.MachineName;

    /// <summary>
    /// Shows a notification of the system. Set by the user interface, which has the window it needs on Windows;
    /// without it, nothing is shown.
    /// </summary>
    public Action<string, string>? Notifier { get; set; }

    public override void ShowNotification(string title, string text) => Notifier?.Invoke(title, text);

    /// <summary>
    /// <c>%LOCALAPPDATA%\ByteHop</c> on Windows, <c>~/.local/share/ByteHop</c> on Linux: data that
    /// can grow large and should not roam with a Windows profile.
    /// </summary>
    public static string DefaultLocalDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppFolderName);

    /// <summary>
    /// Items from the app's drive wait in the local data folder, items from other drives in a hidden
    /// <see cref="TrashStore.VolumeFolderName"/> at the top of their drive. The trash of the first
    /// version, in the roaming data folder, is still read.
    /// </summary>
    public override TrashStore Trash => _trash ??= new TrashStore(
        Path.Combine(_dataDirectory ?? DefaultLocalDataDirectory, "Trash"), Time, VolumeRoots,
        [Path.Combine(DataDirectory, "Trash")]);

    /// <summary>
    /// The tops of all drives (Windows) or mount points (Linux). Network and CD drives are left out:
    /// looking at a disconnected network drive can block for seconds, and items from there are copied
    /// into the local data folder instead.
    /// </summary>
    private static IEnumerable<string> VolumeRoots() =>
        DriveInfo.GetDrives()
            .Where(drive => drive.DriveType is not (DriveType.Network or DriveType.CDRom or DriveType.NoRootDirectory))
            .Select(drive => drive.RootDirectory.FullName)
            .ToList();

    /// <summary>
    /// Creates the device for the running system with the settings from the data folder; creates them
    /// on the first start.
    /// </summary>
    public static DesktopDevice CreateForCurrentPlatform(IFolderPicker? folderPicker = null)
    {
        MoveFormerDataDirectories();
        var settings = new SettingsStore(Path.Combine(DefaultDataDirectory, "settings.json")).LoadOrCreate();
        if (OperatingSystem.IsWindows())
        {
            return new WindowsDevice(settings, folderPicker);
        }

        if (OperatingSystem.IsLinux())
        {
            return new LinuxDevice(settings, folderPicker);
        }

        throw new PlatformNotSupportedException("ByteHop runs on Windows and Linux desktops.");
    }

    /// <summary>
    /// Moves the data folders of earlier versions to the new name, so settings, device name, log and
    /// trash stay. Runs before anything is read from them.
    /// </summary>
    private static void MoveFormerDataDirectories()
    {
        foreach (var folder in new[] { Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData })
        {
            MoveFormerDataDirectories(Environment.GetFolderPath(folder));
        }
    }

    /// <summary>
    /// Takes the newest former folder in <paramref name="parent"/> that exists; older ones stay, since
    /// only one can become the new folder.
    /// </summary>
    internal static void MoveFormerDataDirectories(string parent)
    {
        foreach (var former in FormerAppFolderNames)
        {
            MoveFormerDataDirectory(Path.Combine(parent, former), Path.Combine(parent, AppFolderName));
        }
    }

    /// <summary>
    /// Renames <paramref name="former"/> to <paramref name="current"/> if only the former exists. If the
    /// move fails, for example because a file in it is open, the former folder stays and the app starts
    /// with fresh data; nothing is deleted.
    /// </summary>
    internal static void MoveFormerDataDirectory(string former, string current)
    {
        if (!Directory.Exists(former) || Directory.Exists(current))
        {
            return;
        }

        try
        {
            Directory.Move(former, current);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // keep the former folder untouched
        }
    }

    public override async Task<Share?> PickFolderAsync()
    {
        if (FolderPicker is null)
        {
            throw new InvalidOperationException("No folder picker was provided.");
        }

        var folder = await FolderPicker.PickFolderAsync().ConfigureAwait(false);
        return folder is null ? null : CreateShare(folder);
    }

    public override Task<IReadOnlyList<FileEntry>> ListAsync(FileRef folder) => LocalFileSystem.ListAsync(folder.Path);

    public override Task<Stream> OpenReadAsync(FileRef file) => LocalFileSystem.OpenReadAsync(file.Path);

    public override Task WriteAsync(FileRef target, Stream data) => LocalFileSystem.WriteAsync(target.Path, data);
}
