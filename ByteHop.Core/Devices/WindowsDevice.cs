using System;
using System.IO;
using System.Runtime.InteropServices;
using ByteHop.Core.Files;
using ByteHop.Core.Settings;

namespace ByteHop.Core.Devices;

/// <summary>A Windows computer.</summary>
public sealed class WindowsDevice : DesktopDevice
{
    private const char Separator = '\\';
    private const int PowerRequestSystemRequired = 1;
    private const uint PowerRequestContextSimpleString = 0x1;

    private readonly Lazy<ProtectedPathList> _protectedFolders = new(BuildProtectedFolders);
    private IntPtr _powerRequest;

    public WindowsDevice(DeviceSettings settings, IFolderPicker? folderPicker = null, TimeProvider? time = null,
        string? dataDirectory = null)
        : base(settings, folderPicker, time, dataDirectory)
    {
    }

    public override FileRef NormalizePath(FileRef file)
    {
        var full = Path.GetFullPath(file.Path);
        full = LocalFileSystem.ResolveLinks(full);
        full = ExpandShortNames(full);
        return new FileRef(PathText.TrimEndSeparator(full, Separator));
    }

    public override bool IsSameOrUnder(FileRef path, FileRef root) =>
        PathText.IsSameOrUnder(path.Path, root.Path, StringComparison.OrdinalIgnoreCase, Separator);

    /// <summary>
    /// C:\Windows, Program Files, Program Files (x86), ProgramData, the autostart folders, the PowerShell
    /// profile folders in Documents, and on every
    /// drive System Volume Information and the recycle bin; also any item with the system attribute.
    /// </summary>
    public override bool IsProtectedPath(FileRef file)
    {
        var path = file.Path;
        if (_protectedFolders.Value.Contains(path))
        {
            return true;
        }

        var driveRoot = Path.GetPathRoot(path);
        if (!string.IsNullOrEmpty(driveRoot))
        {
            var perDrive = new ProtectedPathList(
                [Path.Combine(driveRoot, "System Volume Information"), Path.Combine(driveRoot, "$Recycle.Bin")],
                StringComparison.OrdinalIgnoreCase, Separator);
            if (perDrive.Contains(path))
            {
                return true;
            }
        }

        return HasSystemAttribute(path);
    }

    /// <summary>Hidden or system items, such as <c>AppData</c>, <c>NTUSER.DAT</c> and <c>desktop.ini</c>.</summary>
    protected override bool HasHiddenAttribute(string path)
    {
        try
        {
            return (File.Exists(path) || Directory.Exists(path))
                   && (File.GetAttributes(path) & (FileAttributes.Hidden | FileAttributes.System)) != 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true; // what cannot be looked at is not shown either
        }
    }

    /// <summary>Asks Windows not to go to sleep while a transfer runs.</summary>
    public override void KeepAlive(bool active)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        if (active)
        {
            if (_powerRequest == IntPtr.Zero)
            {
                var reason = new ReasonContext
                {
                    Version = 0,
                    Flags = PowerRequestContextSimpleString,
                    SimpleReasonString = "ByteHop transfer",
                };
                var handle = PowerCreateRequest(ref reason);
                if (handle == IntPtr.Zero || handle == new IntPtr(-1))
                {
                    return;
                }

                _powerRequest = handle;
            }

            PowerSetRequest(_powerRequest, PowerRequestSystemRequired);
        }
        else if (_powerRequest != IntPtr.Zero)
        {
            PowerClearRequest(_powerRequest, PowerRequestSystemRequired);
        }
    }

    private static ProtectedPathList BuildProtectedFolders()
    {
        string Folder(Environment.SpecialFolder folder) =>
            Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);

        return new ProtectedPathList(
        [
            Folder(Environment.SpecialFolder.Windows),
            Folder(Environment.SpecialFolder.ProgramFiles),
            Folder(Environment.SpecialFolder.ProgramFilesX86),
            Folder(Environment.SpecialFolder.CommonApplicationData), // ProgramData
            Folder(Environment.SpecialFolder.Startup),
            Folder(Environment.SpecialFolder.CommonStartup),
            // PowerShell runs the profile scripts in there whenever it starts.
            Path.Combine(Folder(Environment.SpecialFolder.MyDocuments), "WindowsPowerShell"),
            Path.Combine(Folder(Environment.SpecialFolder.MyDocuments), "PowerShell"),
        ], StringComparison.OrdinalIgnoreCase, Separator);
    }

    private static bool HasSystemAttribute(string path)
    {
        try
        {
            return (File.Exists(path) || Directory.Exists(path))
                   && (File.GetAttributes(path) & FileAttributes.System) != 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Expands 8.3 short names such as <c>PROGRA~1</c>, which would otherwise slip past the list of
    /// protected folders. Only the existing part of the path can be expanded.
    /// </summary>
    private static string ExpandShortNames(string fullPath)
    {
        if (!OperatingSystem.IsWindows() || !fullPath.Contains('~'))
        {
            return fullPath;
        }

        var existing = fullPath;
        while (!File.Exists(existing) && !Directory.Exists(existing))
        {
            var parent = Path.GetDirectoryName(existing);
            if (string.IsNullOrEmpty(parent))
            {
                return fullPath;
            }

            existing = parent;
        }

        var buffer = new char[1024];
        var length = GetLongPathNameW(existing, buffer, (uint)buffer.Length);
        if (length > buffer.Length)
        {
            buffer = new char[length];
            length = GetLongPathNameW(existing, buffer, (uint)buffer.Length);
        }

        if (length == 0 || length > buffer.Length)
        {
            return fullPath;
        }

        return new string(buffer, 0, (int)length) + fullPath[existing.Length..];
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetLongPathNameW(string shortPath, [Out] char[] longPath, uint bufferLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr PowerCreateRequest(ref ReasonContext context);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool PowerSetRequest(IntPtr request, int requestType);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool PowerClearRequest(IntPtr request, int requestType);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ReasonContext
    {
        public uint Version;
        public uint Flags;
        [MarshalAs(UnmanagedType.LPWStr)] public string SimpleReasonString;
    }
}
