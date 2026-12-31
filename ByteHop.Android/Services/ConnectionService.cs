using System;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics.Drawables;
using Android.Net.Wifi;
using Android.OS;
using ByteHop.Android.Devices;
using ByteHop.Localization;

namespace ByteHop.Android.Services;

/// <summary>
/// Keeps the connection alive while the app is in the background, with a notification that stays as
/// long as the session runs. Type "connectedDevice": a connection to another device in the network;
/// unlike "dataSync" it has no daily time limit. The app is allowed to use it because it holds
/// CHANGE_WIFI_MULTICAST_STATE for finding devices.
/// </summary>
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeConnectedDevice)]
public sealed class ConnectionService : Service
{
    private const string ConnectionChannel = "connection";
    private const string RequestChannel = "requests";
    private const string TransferChannel = "transfers";
    private const int ConnectionNotification = 1;
    private const string ActionDisconnect = "ByteHop.Disconnect";
    private const string ExtraText = "text";

    private PowerManager.WakeLock? _wakeLock;
    private WifiManager.WifiLock? _wifiLock;

    /// <summary>Starts the service with "Verbunden mit …"; called when a session starts.</summary>
    public static void Start(Context context, string text)
    {
        var intent = new Intent(context, typeof(ConnectionService)).PutExtra(ExtraText, text);
        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(26))
            {
                context.StartForegroundService(intent);
            }
            else
            {
                context.StartService(intent);
            }
        }
        catch (Java.Lang.Exception)
        {
            // Android refuses a start from the background; the connection then lasts while the app is visible.
        }
    }

    public static void Stop(Context context) => context.StopService(new Intent(context, typeof(ConnectionService)));

    /// <summary>Changes the text of the running notification, such as during a transfer.</summary>
    public static void Update(Context context, string text) =>
        Manager(context)?.Notify(ConnectionNotification, BuildConnection(context, text));

    /// <summary>
    /// A request that needs an answer on this phone, shown with sound while the app is not visible.
    /// Tapping opens the app, where the question waits.
    /// </summary>
    public static void ShowRequest(Context context, int id, string title, string text)
    {
        EnsureChannels(context);
        var builder = NewBuilder(context, RequestChannel)
            .SetContentTitle(title)
            .SetContentText(text)
            .SetSmallIcon(SmallIcon(context))
            .SetContentIntent(OpenApp(context))
            .SetAutoCancel(true)
            .SetCategory(Notification.CategoryReminder);
        if (!OperatingSystem.IsAndroidVersionAtLeast(26))
        {
#pragma warning disable CA1422 // the channel sets the importance from Android 8 on
            builder.SetPriority((int)NotificationPriority.High);
            builder.SetDefaults(NotificationDefaults.All);
#pragma warning restore CA1422
        }

        Manager(context)?.Notify(id, builder.Build());
    }

    public static void CancelRequest(Context context, int id) => Manager(context)?.Cancel(id);

    /// <summary>A transfer the other device ran is done; tapping opens the app.</summary>
    public static void ShowDone(Context context, int id, string title, string text)
    {
        EnsureChannels(context);
        var notification = NewBuilder(context, TransferChannel)
            .SetContentTitle(title)
            .SetContentText(text)
            .SetSmallIcon(SmallIcon(context))
            .SetContentIntent(OpenApp(context))
            .SetAutoCancel(true)
            .SetCategory(Notification.CategoryStatus)
            .Build();
        Manager(context)?.Notify(id, notification);
    }

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        if (intent?.Action == ActionDisconnect)
        {
            AndroidDevice.Current?.Disconnect();
            return StartCommandResult.NotSticky;
        }

        var notification = BuildConnection(this, intent?.GetStringExtra(ExtraText) ?? Loc.T("Verbunden"));
        if (OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            StartForeground(ConnectionNotification, notification, ForegroundService.TypeConnectedDevice);
        }
        else
        {
            StartForeground(ConnectionNotification, notification);
        }

        AcquireLocks();
        return StartCommandResult.NotSticky; // after the app was killed there is no session to keep
    }

    /// <summary>Swiping the app away ends the connection, as closing it would.</summary>
    public override void OnTaskRemoved(Intent? rootIntent)
    {
        AndroidDevice.Current?.Disconnect();
        StopSelf();
        base.OnTaskRemoved(rootIntent);
    }

    public override void OnDestroy()
    {
        ReleaseLocks();
        StopForeground(StopForegroundFlags.Remove);
        base.OnDestroy();
    }

    /// <summary>
    /// Without these, the phone stops the processor and dozes the Wi-Fi with the screen off, the
    /// heartbeat stops, and the other device ends the session after 45 seconds.
    /// </summary>
    private void AcquireLocks()
    {
        if (_wakeLock is null && GetSystemService(PowerService) is PowerManager power)
        {
            _wakeLock = power.NewWakeLock(WakeLockFlags.Partial, "ByteHop:connection");
            _wakeLock?.SetReferenceCounted(false);
            _wakeLock?.Acquire();
        }

        if (_wifiLock is null && ApplicationContext?.GetSystemService(WifiService) is WifiManager wifi)
        {
#pragma warning disable CA1422 // high-performance mode still works before Android 14; low latency applies after that
            var mode = OperatingSystem.IsAndroidVersionAtLeast(34) ? global::Android.Net.WifiMode.FullLowLatency : global::Android.Net.WifiMode.FullHighPerf;
#pragma warning restore CA1422
            _wifiLock = wifi.CreateWifiLock(mode, "ByteHop:connection");
            _wifiLock?.SetReferenceCounted(false);
            _wifiLock?.Acquire();
        }
    }

    private void ReleaseLocks()
    {
        if (_wakeLock?.IsHeld == true)
        {
            _wakeLock.Release();
        }

        if (_wifiLock?.IsHeld == true)
        {
            _wifiLock.Release();
        }

        _wakeLock = null;
        _wifiLock = null;
    }

    private static Notification BuildConnection(Context context, string text)
    {
        EnsureChannels(context);
        var disconnect = PendingIntent.GetService(context, 1,
            new Intent(context, typeof(ConnectionService)).SetAction(ActionDisconnect),
            PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
        var action = new Notification.Action.Builder(
            Icon.CreateWithResource(context, SmallIcon(context)), Loc.T("Trennen"), disconnect).Build();
        return NewBuilder(context, ConnectionChannel)
            .SetContentTitle("ByteHop")
            .SetContentText(text)
            .SetSmallIcon(SmallIcon(context))
            .SetContentIntent(OpenApp(context))
            .SetOngoing(true)
            .SetOnlyAlertOnce(true)
            .SetShowWhen(false)
            .SetCategory(Notification.CategoryService)
            .AddAction(action)
            .Build();
    }

    private static Notification.Builder NewBuilder(Context context, string channel)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            return new Notification.Builder(context, channel);
        }

#pragma warning disable CA1422 // before Android 8 there are no channels
        return new Notification.Builder(context);
#pragma warning restore CA1422
    }

    private static void EnsureChannels(Context context)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(26) || Manager(context) is not { } manager)
        {
            return;
        }

        // Quiet for the lasting notification, with sound for questions that wait for an answer and for finished transfers.
        manager.CreateNotificationChannel(new NotificationChannel(ConnectionChannel, Loc.T("Verbindung"), NotificationImportance.Low)
        {
            Description = Loc.T("Solange ein Gerät verbunden ist"),
        });
        manager.CreateNotificationChannel(new NotificationChannel(RequestChannel, Loc.T("Anfragen"), NotificationImportance.High)
        {
            Description = Loc.T("Ein verbundenes Gerät wartet auf deine Zustimmung"),
        });
        manager.CreateNotificationChannel(new NotificationChannel(TransferChannel, Loc.T("Übertragungen"), NotificationImportance.Default)
        {
            Description = Loc.T("Ein verbundenes Gerät hat alle Dateien übertragen"),
        });
    }

    /// <summary>Opens the app as the launcher icon would, bringing back the running one.</summary>
    private static PendingIntent? OpenApp(Context context)
    {
        var launch = context.PackageManager?.GetLaunchIntentForPackage(context.PackageName ?? string.Empty);
        if (launch is null)
        {
            return null;
        }

        // Bring back the running window, never start a second one (see MainActivity's launch mode).
        launch.SetFlags(ActivityFlags.NewTask | ActivityFlags.SingleTop | ActivityFlags.ClearTop);
        return PendingIntent.GetActivity(context, 0, launch, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
    }

    /// <summary>The white status bar symbol; the app icon if it is missing.</summary>
    private static int SmallIcon(Context context)
    {
        var id = context.Resources?.GetIdentifier("ic_stat_bytehop", "drawable", context.PackageName) ?? 0;
        return id != 0 ? id : context.ApplicationInfo?.Icon ?? 0;
    }

    private static NotificationManager? Manager(Context context) =>
        context.GetSystemService(NotificationService) as NotificationManager;
}
