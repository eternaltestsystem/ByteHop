using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;

namespace ByteHop.Services;

/// <summary>
/// Notifications of the system on computers. Windows: the message of a short-lived symbol in the notification
/// area, which Windows 10 and 11 show as a toast in their notification centre. Linux: <c>notify-send</c>,
/// part of nearly every desktop. Where neither works, nothing is shown.
/// </summary>
internal static class DesktopNotifier
{
    private const int AddIcon = 0;
    private const int DeleteIcon = 2;
    private const int WithIcon = 0x2;
    private const int WithTip = 0x4;
    private const int WithInfo = 0x10;
    private const int OwnIcon = 0x4;
    private const int LargeIcon = 0x20;
    private const int ApplicationIcon = 32512;

    /// <summary>How long the symbol stays: long enough for Windows to show the message.</summary>
    private static readonly TimeSpan IconLifetime = TimeSpan.FromSeconds(10);

    private static int _nextIconId;

    public static void Show(TopLevel? window, string title, string text)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                ShowOnWindows(window, title, text);
            }
            else if (OperatingSystem.IsLinux())
            {
                ShowOnLinux(title, text);
            }
        }
        catch (Exception e) when (e is Win32Exception or ExternalException or DllNotFoundException or EntryPointNotFoundException
                                      or InvalidOperationException)
        {
            // A notification is a courtesy: the transfer is done either way.
        }
    }

    private static void ShowOnWindows(TopLevel? window, string title, string text)
    {
        if (window?.TryGetPlatformHandle()?.Handle is not { } owner || owner == IntPtr.Zero)
        {
            return;
        }

        var ownIcon = ExtractIconW(IntPtr.Zero, Environment.ProcessPath ?? string.Empty, 0);
        var icon = ownIcon > 1 ? ownIcon : LoadIconW(IntPtr.Zero, ApplicationIcon);
        var data = new NotifyIconData
        {
            Size = Marshal.SizeOf<NotifyIconData>(),
            Owner = owner,
            Id = Interlocked.Increment(ref _nextIconId),
            Flags = WithIcon | WithTip | WithInfo,
            Icon = icon,
            Tip = "ByteHop",
            Info = Clip(text, 255),
            InfoTitle = Clip(title, 63),
            InfoFlags = OwnIcon | LargeIcon,
            BalloonIcon = icon,
        };
        if (!Shell_NotifyIconW(AddIcon, ref data))
        {
            Release(ownIcon);
            return;
        }

        _ = Task.Delay(IconLifetime).ContinueWith(_ =>
        {
            Shell_NotifyIconW(DeleteIcon, ref data);
            Release(ownIcon);
        }, TaskScheduler.Default);
    }

    private static void Release(IntPtr ownIcon)
    {
        if (ownIcon > 1)
        {
            DestroyIcon(ownIcon);
        }
    }

    private static void ShowOnLinux(string title, string text)
    {
        var start = new ProcessStartInfo("notify-send") { UseShellExecute = false };
        start.ArgumentList.Add("--app-name=ByteHop");
        start.ArgumentList.Add("--"); // a title starting with "-" is no option
        start.ArgumentList.Add(title);
        // Many notification services read the text as simple markup.
        start.ArgumentList.Add(text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;"));
        using var process = Process.Start(start);
    }

    private static string Clip(string value, int length) => value.Length <= length ? value : value[..(length - 1)] + "…";

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIconW(int message, ref NotifyIconData data);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr ExtractIconW(IntPtr instance, string file, int index);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadIconW(IntPtr instance, int name);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);

    /// <summary>NOTIFYICONDATAW of the Windows API.</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int Size;
        public IntPtr Owner;
        public int Id;
        public int Flags;
        public int CallbackMessage;
        public IntPtr Icon;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Tip;

        public int State;
        public int StateMask;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string Info;

        public int TimeoutOrVersion;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string InfoTitle;

        public int InfoFlags;
        public Guid Item;
        public IntPtr BalloonIcon;
    }
}
