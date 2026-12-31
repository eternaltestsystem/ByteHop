using Android.App;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;

namespace ByteHop.Android
{
    [Application]
    public class Application : AvaloniaAndroidApplication<App>
    {
        protected Application(nint javaReference, JniHandleOwnership transfer) : base(javaReference, transfer)
        {
        }

        protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
        {
            AppHost.DeviceFactory = picker => Devices.AndroidDevice.Create(this, picker);
            AppHost.Updater = new Services.AndroidAppUpdater(this);
            return base.CustomizeAppBuilder(builder)
                .WithInterFont();
        }
    }
}