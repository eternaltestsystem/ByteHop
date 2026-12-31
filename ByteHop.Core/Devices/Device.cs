using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ByteHop.Core.Connection;
using ByteHop.Core.Discovery;
using ByteHop.Core.Files;
using ByteHop.Core.Sessions;
using ByteHop.Core.Settings;

namespace ByteHop.Core.Devices;

/// <summary>
/// One device running ByteHop. It is server and client at the same time. Everything that works the
/// same on every system lives here; subclasses contain only what differs per system.
/// </summary>
/// <remarks>
/// Rights are always checked here, on the device that owns the files – never only in the user
/// interface of the other device.
/// </remarks>
public abstract partial class Device : IAsyncDisposable
{
    /// <summary>TCP port for connections, announced via mDNS.</summary>
    public const int DefaultPort = 47813;

    private IDisposable? _networkLock;
    private int _discoveryPort = DefaultPort;
    private TransferJournal? _journal;

    protected Device(DeviceSettings settings, IFolderPicker? folderPicker = null, TimeProvider? time = null)
    {
        Settings = settings;
        FolderPicker = folderPicker;
        Time = time ?? TimeProvider.System;
        DeleteMode = new DeleteMode(Time);
        Connections = new ConnectionManager(
            () => new LocalIdentity(Settings.DeviceId, Name, MachineName, PlatformName, Settings.DeviceKey), Time)
        {
            RequestHandler = HandleRequestAsync,
        };
        HookActivityLog();
    }

    /// <summary>Raised after <see cref="RefreshAnnouncementAsync"/> replaced <see cref="Discovery"/>.</summary>
    public event EventHandler? DiscoveryRestarted;

    /// <summary>Raised when <see cref="HasStorageAccess"/> may have changed, for example after the settings page.</summary>
    public event EventHandler? StorageAccessChanged;

    /// <summary>
    /// Raised when the app comes back on screen (phones). What the interface opened while the app was
    /// in the background, such as a question from the other device, is built again then.
    /// </summary>
    public event EventHandler? ReturnedToForeground;

    public DeviceSettings Settings { get; }

    public string Name => Settings.DisplayName;

    /// <summary>Delete mode of this device, for deletes requested by another device.</summary>
    public DeleteMode DeleteMode { get; }

    /// <summary>Incoming and outgoing connections; one session at a time.</summary>
    public ConnectionManager Connections { get; }

    /// <summary>Running device discovery, or <c>null</c> before <see cref="StartDiscoveryAsync"/>.</summary>
    public MdnsServiceDiscovery? Discovery { get; private set; }

    protected IFolderPicker? FolderPicker { get; }

    protected TimeProvider Time { get; }

    /// <summary>"Windows", "Linux" or "Android", announced to other devices.</summary>
    public virtual string PlatformName =>
        OperatingSystem.IsAndroid() ? "Android"
        : OperatingSystem.IsWindows() ? "Windows"
        : OperatingSystem.IsLinux() ? "Linux"
        : "Unbekannt";

    /// <summary>
    /// False on Android until the user allowed "all files access"; computers always have access.
    /// </summary>
    public virtual bool HasStorageAccess => true;

    /// <summary>
    /// Where browsing this device's own folders starts besides its shares: the home folder on a computer,
    /// internal storage and SD cards on a phone.
    /// </summary>
    public virtual IReadOnlyList<StorageRoot> StorageRoots
    {
        get
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return string.IsNullOrEmpty(home) || !Directory.Exists(home)
                ? []
                : [new StorageRoot(StorageRootKind.Home, new FileRef(home))];
        }
    }

    /// <summary>
    /// True where the system's folder dialog cannot offer every folder (Android: not the top level
    /// and not Download), so the app shows its own folder list from <see cref="StorageRoots"/>.
    /// </summary>
    public virtual bool UsesOwnFolderBrowser => false;

    /// <summary>
    /// The app's trash for what other devices deleted here. Desktops keep it in the app's data folder,
    /// Android in the app's folder on the shared storage.
    /// </summary>
    public abstract TrashStore Trash { get; }

    /// <summary>Broken-off transfers on this device, to continue them; in the data folder.</summary>
    public TransferJournal Journal => _journal ??= new TransferJournal(Path.Combine(DataDirectory, "transfers.json"), Time);

    /// <summary>
    /// False while a phone app is in the background. The interface then leaves its dialogs alone and
    /// shows them on return, as Android has no drawing surface for new views meanwhile.
    /// </summary>
    public virtual bool IsOnScreen => true;

    /// <summary>Name of the computer or phone; appended when two device names clash.</summary>
    public abstract string MachineName { get; }

    /// <summary>Folder for settings, trash and partial files.</summary>
    public abstract string DataDirectory { get; }

    /// <summary>
    /// The addresses other devices can type in to reach this one, for example "192.168.178.23", with the
    /// port only when it is not <see cref="DefaultPort"/>. Empty while there is no network.
    /// </summary>
    public IReadOnlyList<string> OwnAddresses()
    {
        var port = Connections.Port;
        return PrivateNetwork.LocalIPv4Addresses()
            .Select(address => port is 0 or DefaultPort ? address.ToString() : $"{address}:{port}")
            .ToList();
    }

    // ----- Shared behaviour -----

    /// <summary>
    /// Starts accepting connections, announces this device in the local network and starts looking
    /// for others. If <paramref name="port"/> is taken, any free port is used and announced.
    /// </summary>
    public async Task StartDiscoveryAsync(int port = DefaultPort, CancellationToken cancellationToken = default)
    {
        if (Discovery is not null)
        {
            return;
        }

        PurgeExpired();
        NetworkStartException.Run(NetworkStep.Listen, () => Connections.Start(port));
        port = Connections.Port;

        _networkLock ??= AcquireNetworkLock();
        _discoveryPort = port;
        var discovery = new MdnsServiceDiscovery(
            new LocalService(Settings.DeviceId, Name, MachineName, port, PlatformName), Time, () => Settings.ListedDeviceLimit);
        try
        {
            await discovery.StartAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await discovery.DisposeAsync().ConfigureAwait(false);
            _networkLock?.Dispose();
            _networkLock = null;
            throw;
        }

        Discovery = discovery;
    }

    /// <summary>
    /// Announces the current name again, for example after the user renamed the device. Others see the
    /// new name at once because the old announcement says goodbye first.
    /// </summary>
    public async Task RefreshAnnouncementAsync(CancellationToken cancellationToken = default)
    {
        if (Discovery is null)
        {
            return;
        }

        var old = Discovery;
        Discovery = null;
        await old.DisposeAsync().ConfigureAwait(false);
        await StartDiscoveryAsync(_discoveryPort, cancellationToken).ConfigureAwait(false);
        DiscoveryRestarted?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Asks <paramref name="peer"/> for a connection. It then shows a code, which the user enters via
    /// <see cref="OutgoingConnection.SubmitCodeAsync"/>.
    /// </summary>
    public Task<OutgoingConnection> ConnectAsync(Peer peer, ViewMode mode, CancellationToken cancellationToken = default) =>
        ConnectLoggedAsync(peer, mode, cancellationToken);

    /// <summary>
    /// True if nothing may be created, replaced or deleted inside <paramref name="folder"/>: system folders,
    /// and on Android the top level of a storage. Not the same as <see cref="IsProtectedPath"/> on the folder
    /// itself: Android's Download may not be deleted or replaced, but files inside it may.
    /// </summary>
    public bool IsReadOnlyFolder(FileRef folder)
    {
        var normalized = NormalizePath(folder);
        return IsProtectedPath(NormalizePath(new FileRef(Path.Combine(normalized.Path, ".bytehop-check"))));
    }

    /// <summary>Opens the system page where the user allows access to all files.</summary>
    public virtual void RequestStorageAccess()
    {
    }

    protected void OnStorageAccessChanged() => StorageAccessChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Handles a delete requested by another device: needs "allow delete", active delete mode, a path
    /// inside the share and outside system folders. The item goes to the app's trash.
    /// </summary>
    /// <exception cref="RequestDeniedException">One of the conditions is not met.</exception>
    /// <param name="deletedBy">The device that asked, shown in the trash.</param>
    public async Task DeleteAsync(Share share, FileRef file, string? deletedBy = null)
    {
        if (!Settings.AllowDelete)
        {
            throw new RequestDeniedException(DenialReason.DeleteNotAllowed);
        }

        if (!DeleteMode.IsActive)
        {
            throw new RequestDeniedException(DenialReason.DeleteModeInactive);
        }

        var root = NormalizePath(share.Root);
        var target = NormalizePath(file);
        if (!IsSameOrUnder(target, root))
        {
            throw new RequestDeniedException(DenialReason.OutsideShare, file.Path);
        }

        if (IsSameOrUnder(root, target))
        {
            throw new RequestDeniedException(DenialReason.ShareRoot, file.Path);
        }

        if (IsHiddenFromOthers(root, target))
        {
            throw new RequestDeniedException(DenialReason.NotFound, file.Path);
        }

        if (IsProtectedPath(target) || ContainsProtectedPath(target) || ContainsOwnData(target))
        {
            throw new RequestDeniedException(DenialReason.ProtectedPath, file.Path);
        }

        await Task.Run(() => Trash.Move(target.Path, deletedBy)).ConfigureAwait(false);
    }

    protected void OnReturnedToForeground() => ReturnedToForeground?.Invoke(this, EventArgs.Empty);

    /// <summary>Broken-off transfers with this device, newest first.</summary>
    public IReadOnlyList<PendingTransfer> PendingTransfersWith(Peer peer) => Journal.PendingWith(peer.Id);

    /// <summary>
    /// Removes trash items older than 30 days and broken-off transfers older than 7 days with their
    /// partial files; called at start and every hour.
    /// </summary>
    public void PurgeExpired()
    {
        PurgeTrash();
        try
        {
            Journal.Purge();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Tried again in an hour.
        }
    }

    /// <summary>Removes trash items older than 30 days.</summary>
    public int PurgeTrash()
    {
        try
        {
            return Trash.Purge();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return 0; // tried again next time
        }
    }

    /// <summary>
    /// True if a folder holds something protected, such as a Windows file with the system attribute;
    /// such a folder is not deleted as a whole. Links are not followed.
    /// </summary>
    private bool ContainsProtectedPath(FileRef folder)
    {
        if (!Directory.Exists(folder.Path))
        {
            return false;
        }

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };
        return Directory.EnumerateFileSystemEntries(folder.Path, "*", options)
            .Any(path => IsProtectedPath(new FileRef(path)));
    }

    /// <summary>True if a relative path leads into or through a hidden trash folder of a drive.</summary>
    protected static bool IsInVolumeTrash(string relativePath) =>
        relativePath.Split('/', '\\').Any(TrashStore.IsVolumeFolderName);

    /// <summary>
    /// Turns a path sent by the other device (relative to the share, with <c>/</c>) into a file of this
    /// device. Escapes such as <c>..</c>, absolute paths and links pointing outside are refused.
    /// </summary>
    /// <exception cref="RequestDeniedException">
    /// The path leaves the share, or leads into a hidden trash folder or anything else
    /// <see cref="IsHiddenFromOthers"/> keeps away.
    /// </exception>
    public FileRef ResolveInShare(Share share, string relativePath)
    {
        // Deleted items on a shared drive stay out of reach, as if the folder did not exist.
        if (IsInVolumeTrash(relativePath))
        {
            throw new RequestDeniedException(DenialReason.NotFound, relativePath);
        }

        var root = NormalizePath(share.Root);
        var relative = relativePath.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
        var target = NormalizePath(new FileRef(Path.Combine(root.Path, relative)));

        if (!IsSameOrUnder(target, root))
        {
            throw new RequestDeniedException(DenialReason.OutsideShare, relativePath);
        }

        // Answered like a missing path, so the other device learns nothing about what is there.
        if (IsHiddenFromOthers(root, target))
        {
            throw new RequestDeniedException(DenialReason.NotFound, relativePath);
        }

        return target;
    }

    /// <summary>
    /// The folders this device shares, as chosen on the shares page. Missing folders are left out, and
    /// a folder inside another shared folder is covered by that one.
    /// </summary>
    public IReadOnlyList<Share> GetShares()
    {
        var roots = new List<FileRef>();
        foreach (var path in Settings.SharedFolders)
        {
            try
            {
                var root = NormalizePath(new FileRef(path));
                if (Directory.Exists(root.Path))
                {
                    roots.Add(root);
                }
            }
            catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
            {
                // An unreadable entry is simply not offered.
            }
        }

        var top = roots
            .Where(root => !roots.Any(other => other.Path != root.Path && IsSameOrUnder(root, other)))
            .DistinctBy(root => root.Path)
            .ToList();
        return top
            .Select(root => new Share(ShareIdOf(root), ShareNameOf(root, top), root))
            .ToList();
    }

    /// <summary>The same folder keeps the same id across starts, so the other device can stay in it.</summary>
    private static string ShareIdOf(FileRef root) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(root.Path)))[..12];

    /// <summary>The folder's name; where two shares have the same name, the full path tells them apart.</summary>
    private static string ShareNameOf(FileRef root, IReadOnlyList<FileRef> all)
    {
        static string NameOf(FileRef r)
        {
            var name = Path.GetFileName(r.Path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            return string.IsNullOrEmpty(name) ? r.Path : name;
        }

        var name = NameOf(root);
        return all.Count(other => NameOf(other) == name) > 1 && name != root.Path ? $"{name} ({root.Path})" : name;
    }

    public async ValueTask DisposeAsync()
    {
        if (Discovery is not null)
        {
            await Discovery.DisposeAsync().ConfigureAwait(false);
            Discovery = null;
        }

        await Connections.DisposeAsync().ConfigureAwait(false);
        _networkLock?.Dispose();
        _networkLock = null;
        GC.SuppressFinalize(this);
    }

    // ----- Implemented per platform -----

    public abstract Task<Share?> PickFolderAsync();

    public abstract Task<IReadOnlyList<FileEntry>> ListAsync(FileRef folder);

    public abstract Task<Stream> OpenReadAsync(FileRef file);

    public abstract Task WriteAsync(FileRef target, Stream data);

    /// <summary>
    /// True if nothing may be created, overwritten or deleted here (system folders are read-only).
    /// Expects a path from <see cref="NormalizePath"/>.
    /// </summary>
    public abstract bool IsProtectedPath(FileRef file);

    /// <summary>Keeps the device awake and connected while a transfer runs.</summary>
    public abstract void KeepAlive(bool active);

    /// <summary>A notification of the system, such as when a transfer the other device ran is done.</summary>
    public abstract void ShowNotification(string title, string text);

    /// <summary>Absolute path with <c>..</c> and links resolved, in the form the system compares.</summary>
    public abstract FileRef NormalizePath(FileRef file);

    /// <summary>True if <paramref name="path"/> equals <paramref name="root"/> or lies below it.</summary>
    public abstract bool IsSameOrUnder(FileRef path, FileRef root);

    /// <summary>
    /// Whatever the system needs so discovery packets arrive, for example the Wi-Fi multicast lock on
    /// Android. Released when the device is disposed.
    /// </summary>
    protected virtual IDisposable? AcquireNetworkLock() => null;

    /// <summary>Creates a share for a chosen folder.</summary>
    protected Share CreateShare(FileRef folder)
    {
        var normalized = NormalizePath(folder);
        var name = Path.GetFileName(normalized.Path.TrimEnd(Path.DirectorySeparatorChar));
        return new Share(Guid.NewGuid().ToString("N")[..12], string.IsNullOrEmpty(name) ? normalized.Path : name,
            normalized);
    }
}
