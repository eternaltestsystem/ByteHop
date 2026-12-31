using Android.App;
using Android.Content.PM;
using Android.OS;
using Android.Runtime;
using Avalonia.Android;
using ByteHop.Android.Devices;
using ByteHop.Views;

namespace ByteHop.Android;

[Activity(
    Label = "ByteHop",
    Theme = "@style/MyTheme.NoActionBar",
    Icon = "@mipmap/ic_launcher",
    MainLauncher = true,
    // Exactly one window: a tap on a notification brings back the running one. A second window on top
    // shared the single Avalonia view with the first and showed the dimmed backdrop without the dialog.
    LaunchMode = LaunchMode.SingleTask,
    // Changes the app handles itself instead of letting Android build a new window: a new window came
    // up with a broken layout (see MainView.RefreshLayout).
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode
                           | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize
                           | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation)]
public class MainActivity : AvaloniaMainActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        AndroidDevice.CurrentActivity = this;
        base.OnCreate(savedInstanceState);
    }

    /// <summary>Back from the settings page: the user may have allowed access to all files.</summary>
    protected override void OnResume()
    {
        base.OnResume();
        AndroidDevice.CurrentActivity = this;
        AndroidDevice.IsInForeground = true;
        AndroidDevice.Current?.CheckStorageAccess();
    }

    /// <summary>
    /// The window is on screen and can draw: now its size and the system bars are known, so the view
    /// lays itself out again.
    /// </summary>
    public override void OnWindowFocusChanged(bool hasFocus)
    {
        base.OnWindowFocusChanged(hasFocus);
        if (hasFocus && Content is MainView view)
        {
            view.ScheduleRefreshLayout();
        }
    }

    /// <summary>From here on, questions from the other device come as a notification.</summary>
    protected override void OnPause()
    {
        AndroidDevice.IsInForeground = false;
        base.OnPause();
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        AndroidDevice.Current?.CheckStorageAccess();
    }

    protected override void OnDestroy()
    {
        if (AndroidDevice.CurrentActivity == this)
        {
            AndroidDevice.CurrentActivity = null;
        }

        base.OnDestroy();
    }
}
