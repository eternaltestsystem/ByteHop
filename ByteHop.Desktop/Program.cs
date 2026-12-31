using System;
using Avalonia;
using ByteHop.Core.Devices;
using Velopack;

namespace ByteHop.Desktop;

sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        // First of all: during installing, updating and uninstalling Velopack starts the program with its own
        // arguments and ends it here. Downloaded updates are installed only when the user asks for it
        // (see UpdatesViewModel), not by themselves at the next start.
        VelopackApp.Build().SetAutoApplyOnStartup(false).Run();

        AppHost.Updater = new VelopackUpdater();

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
    {
        AppHost.DeviceFactory = picker => DesktopDevice.CreateForCurrentPlatform(picker);
        return AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
    }
}