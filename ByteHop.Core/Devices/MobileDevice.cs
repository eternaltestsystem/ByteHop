using System;
using ByteHop.Core.Files;
using ByteHop.Core.Settings;

namespace ByteHop.Core.Devices;

/// <summary>
/// Base class for phones. The system may stop a phone app in the background, so transfers only run
/// while the app is visible or shows a notification.
/// </summary>
public abstract class MobileDevice : Device
{
    protected MobileDevice(DeviceSettings settings, IFolderPicker? folderPicker = null, TimeProvider? time = null)
        : base(settings, folderPicker, time)
    {
    }
}
