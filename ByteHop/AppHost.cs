using System;
using ByteHop.Core.Devices;
using ByteHop.Core.Files;
using ByteHop.Services;

namespace ByteHop;

/// <summary>
/// Connects the shared user interface with the platform projects. Each platform's start-up code sets
/// <see cref="DeviceFactory"/> before the app starts, because only it knows which device class applies.
/// </summary>
public static class AppHost
{
    /// <summary>Creates the device of this platform; the folder picker comes from the user interface.</summary>
    public static Func<IFolderPicker, Device>? DeviceFactory { get; set; }

    /// <summary>
    /// Updates from GitHub: Velopack on computers, the APK on Android. The desktop shortcut belongs to the
    /// installer (Windows) and the install script (Linux), not to the app.
    /// </summary>
    public static IAppUpdater? Updater { get; set; }
}
