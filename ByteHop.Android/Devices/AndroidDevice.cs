using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Android.Content;
using Android.Net.Wifi;
using Android.OS;
using ByteHop.Android.Services;
using ByteHop.Core.Devices;
using ByteHop.Core.Files;
using ByteHop.Core.Sessions;
using ByteHop.Core.Settings;
using ByteHop.Localization;
using AndroidEnvironment = Android.OS.Environment;

namespace ByteHop.Android.Devices;

/// <summary>
/// An Android phone. Works with the permission "all files access" and therefore with normal paths;
/// the user has to switch it on once in the Android settings.
/// </summary>
public sealed class AndroidDevice : MobileDevice
{
    private const char Separator = '/';

    /// <summary>Asks for the old storage permissions before Android 11; any number works.</summary>
    private const int StoragePermissionRequest = 4711;

    /// <summary>Asks for permission to show notifications (Android 13 and later).</summary>
    private const int NotificationPermissionRequest = 4712;

    /// <summary>Notification ids of questions waiting for an answer; the lasting one is 1.</summary>
    private static int _nextRequestNotification = 100;
    private static bool _isInForeground;

    private readonly Context _context;
    private TrashStore? _trash;
    private PowerManager.WakeLock? _wakeLock;
    private bool _hadStorageAccess;

    public AndroidDevice(Context context, DeviceSettings settings, IFolderPicker? folderPicker = null,
        TimeProvider? time = null)
        : base(settings, folderPicker, time)
    {
        _context = context.ApplicationContext ?? context;
        _hadStorageAccess = HasStorageAccess;
        Current = this;
        Connections.SessionStarted += (_, session) => OnSessionStarted(session);
        Connections.RequestReceived += (_, request) => NotifyConnectRequest(request);
        ApprovalRequested += (_, request) => NotifyApproval(request);
    }

    /// <summary>True while the app is on screen; set by the activity.</summary>
    public static bool IsInForeground
    {
        get => _isInForeground;
        set
        {
            var back = value && !_isInForeground;
            _isInForeground = value;
            if (back)
            {
                Current?.OnReturnedToForeground();
            }
        }
    }

    public override bool IsOnScreen => IsInForeground;

    /// <summary>The running device, so the activity can report a changed permission.</summary>
    public static AndroidDevice? Current { get; private set; }

    /// <summary>The visible activity; needed to ask for permissions before Android 11.</summary>
    public static global::Android.App.Activity? CurrentActivity { get; set; }

    /// <summary>
    /// Android 11 and later: the special permission "all files access", switched on in the settings.
    /// Before: the storage permissions, asked for in a system dialog.
    /// </summary>
    public override bool HasStorageAccess
    {
        get
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(30))
            {
                return AndroidEnvironment.IsExternalStorageManager;
            }

            return _context.CheckSelfPermission(global::Android.Manifest.Permission.WriteExternalStorage)
                   == global::Android.Content.PM.Permission.Granted;
        }
    }

    public override bool UsesOwnFolderBrowser => true;

    public override IReadOnlyList<StorageRoot> StorageRoots =>
        RootPaths()
            .Select((path, index) => new StorageRoot(index == 0 ? StorageRootKind.Internal : StorageRootKind.Removable,
                new FileRef(path)))
            .ToList();

    public override string DataDirectory =>
        _context.FilesDir?.AbsolutePath ?? throw new InvalidOperationException("The app has no data folder.");

    /// <summary>The name the user gave the phone in the Android settings, else manufacturer and model.</summary>
    public override string MachineName
    {
        get
        {
            var name = global::Android.Provider.Settings.Global.GetString(_context.ContentResolver, "device_name");
            return string.IsNullOrWhiteSpace(name) ? $"{Build.Manufacturer} {Build.Model}".Trim() : name;
        }
    }

    /// <summary>
    /// The trash lies in the app's folder on the shared storage, so deleted files stay on the same
    /// volume and are not copied into the small internal memory.
    /// </summary>
    public override TrashStore Trash => _trash ??= new TrashStore(
        Path.Combine(_context.GetExternalFilesDir(null)?.AbsolutePath ?? DataDirectory, "Trash"), Time);

    /// <summary>Ends the running session; the "Trennen" button of the notification.</summary>
    public void Disconnect()
    {
        if (Connections.ActiveSession is { } session)
        {
            _ = session.DisconnectAsync();
        }
    }

    /// <summary>
    /// A session keeps running in the background: the connection service shows a lasting notification
    /// until the session ends.
    /// </summary>
    private void OnSessionStarted(Session session)
    {
        AskForNotifications();
        session.Ended += (_, _) => ConnectionService.Stop(_context);
        if (session.IsActive)
        {
            ConnectionService.Start(_context, Loc.F("Verbunden mit {0}", session.Peer.Name));
        }
    }

    /// <summary>Without this permission (Android 13 and later) the notifications stay hidden; the connection holds anyway.</summary>
    private void AskForNotifications()
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
        {
            var permission = global::Android.Manifest.Permission.PostNotifications;
            if (_context.CheckSelfPermission(permission) != global::Android.Content.PM.Permission.Granted)
            {
                CurrentActivity?.RunOnUiThread(() =>
                    CurrentActivity?.RequestPermissions([permission], NotificationPermissionRequest));
            }
        }
    }

    /// <summary>In the background, a question about files would go unseen and run out after 120 seconds.</summary>
    private void NotifyApproval(ApprovalRequest request)
    {
        if (IsInForeground || request.Answer.IsCompleted)
        {
            return;
        }

        var name = request.Peer.Name;
        var title = request.Kind switch
        {
            ApprovalKind.Pull => Loc.F("{0} möchte Dateien herunterladen", name),
            ApprovalKind.Push => Loc.F("{0} möchte Dateien hochladen", name),
            ApprovalKind.Delete => Loc.F("{0} möchte Dateien löschen", name),
            _ => Loc.F("{0} möchte den Löschmodus einschalten", name),
        };
        ShowUntilAnswered(title, Loc.T("Tippen zum Antworten. Ohne Antwort wird nach 2 Minuten abgelehnt."),
            handler => request.Finished += (_, _) => handler());
    }

    /// <summary>Someone wants to connect while the app is in the background: the code is in the app.</summary>
    private void NotifyConnectRequest(IncomingRequest request)
    {
        if (IsInForeground)
        {
            return;
        }

        ShowUntilAnswered(Loc.F("{0} möchte sich verbinden", request.Peer.Name), Loc.T("Tippen, um den Code zu sehen."),
            handler => request.Finished += (_, _) => handler());
    }

    private void ShowUntilAnswered(string title, string text, Action<Action> onFinished)
    {
        var id = System.Threading.Interlocked.Increment(ref _nextRequestNotification);
        ConnectionService.ShowRequest(_context, id, title, text);
        onFinished(() => ConnectionService.CancelRequest(_context, id));
    }

    public override void RequestStorageAccess()
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            // The page for this app only; some phones lack it, then the list of all apps.
            var packageUri = global::Android.Net.Uri.Parse("package:" + _context.PackageName);
            var intent = new Intent(global::Android.Provider.Settings.ActionManageAppAllFilesAccessPermission, packageUri);
            intent.AddFlags(ActivityFlags.NewTask);
            try
            {
                _context.StartActivity(intent);
            }
            catch (ActivityNotFoundException)
            {
                var all = new Intent(global::Android.Provider.Settings.ActionManageAllFilesAccessPermission);
                all.AddFlags(ActivityFlags.NewTask);
                _context.StartActivity(all);
            }

            return;
        }

        CurrentActivity?.RequestPermissions(
            [global::Android.Manifest.Permission.ReadExternalStorage, global::Android.Manifest.Permission.WriteExternalStorage],
            StoragePermissionRequest);
    }

    /// <summary>Called by the activity when it comes back to the front or a permission dialog closed.</summary>
    public void CheckStorageAccess()
    {
        var now = HasStorageAccess;
        if (now != _hadStorageAccess)
        {
            _hadStorageAccess = now;
            OnStorageAccessChanged();
        }
    }

    /// <summary>Creates the device with the settings from the app's data folder.</summary>
    public static AndroidDevice Create(Context context, IFolderPicker? folderPicker = null)
    {
        var dataDirectory = context.FilesDir?.AbsolutePath
                            ?? throw new InvalidOperationException("The app has no data folder.");
        var settings = new SettingsStore(Path.Combine(dataDirectory, "settings.json")).LoadOrCreate();
        return new AndroidDevice(context, settings, folderPicker);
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

    public override FileRef NormalizePath(FileRef file)
    {
        var full = LocalFileSystem.ResolveLinks(Path.GetFullPath(file.Path));
        return new FileRef(PathText.TrimEndSeparator(full, Separator));
    }

    public override bool IsSameOrUnder(FileRef path, FileRef root) =>
        PathText.IsSameOrUnder(path.Path, root.Path, StringComparison.Ordinal, Separator);

    /// <summary>System partitions and the top level of each storage volume are read-only.</summary>
    public override bool IsProtectedPath(FileRef file) => AndroidPathRules.IsProtected(file.Path, RootPaths());

    /// <summary>The folders of other apps (<c>Android/data</c>, <c>Android/obb</c>) stay out of the other device's sight.</summary>
    protected override bool IsHiddenLocation(string path) => AndroidPathRules.IsAppDataPath(path, RootPaths());

    public override void ShowNotification(string title, string text) =>
        ConnectionService.ShowDone(_context, System.Threading.Interlocked.Increment(ref _nextRequestNotification), title, text);

    /// <summary>
    /// Holds a partial wake lock while a transfer runs, and says so in the lasting notification. The
    /// connection service keeps the app alive in the background.
    /// </summary>
    public override void KeepAlive(bool active)
    {
        if (Connections.ActiveSession is { IsActive: true } session)
        {
            ConnectionService.Update(_context, active
                ? Loc.F("Überträgt Dateien mit {0}", session.Peer.Name)
                : Loc.F("Verbunden mit {0}", session.Peer.Name));
        }

        if (active)
        {
            if (_wakeLock is null && _context.GetSystemService(Context.PowerService) is PowerManager power)
            {
                _wakeLock = power.NewWakeLock(WakeLockFlags.Partial, "ByteHop:transfer");
                _wakeLock?.SetReferenceCounted(false);
            }

            _wakeLock?.Acquire();
        }
        else if (_wakeLock?.IsHeld == true)
        {
            _wakeLock.Release();
        }
    }

    /// <summary>Without a multicast lock, Android drops the mDNS packets of other devices.</summary>
    protected override IDisposable? AcquireNetworkLock()
    {
        if (_context.GetSystemService(Context.WifiService) is not WifiManager wifi)
        {
            return null;
        }

        var multicastLock = wifi.CreateMulticastLock("ByteHop.Discovery");
        if (multicastLock is null)
        {
            return null;
        }

        multicastLock.SetReferenceCounted(false);
        multicastLock.Acquire();
        return new Releaser(() =>
        {
            if (multicastLock.IsHeld)
            {
                multicastLock.Release();
            }
        });
    }

    /// <summary>Primary shared storage first, then SD cards.</summary>
    private IReadOnlyList<string> RootPaths()
    {
        var roots = new List<string>();

#pragma warning disable CA1422 // Still valid with "all files access"; the replacement needs a Context per volume.
        var primary = AndroidEnvironment.ExternalStorageDirectory?.AbsolutePath;
#pragma warning restore CA1422
        if (!string.IsNullOrEmpty(primary))
        {
            roots.Add(primary);
        }

        foreach (var appFolder in _context.GetExternalFilesDirs(null) ?? [])
        {
            if (appFolder?.AbsolutePath is { } path && AndroidPathRules.StorageRootFromAppFolder(path) is { } root)
            {
                roots.Add(root);
            }
        }

        return roots.Distinct(StringComparer.Ordinal).ToList();
    }

    private sealed class Releaser(Action release) : IDisposable
    {
        private Action? _release = release;

        public void Dispose()
        {
            _release?.Invoke();
            _release = null;
        }
    }
}
