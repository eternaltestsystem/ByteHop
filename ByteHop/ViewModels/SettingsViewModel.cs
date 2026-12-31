using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using ByteHop.Core.Devices;
using ByteHop.Core.Naming;
using ByteHop.Core.Settings;
using ByteHop.Localization;

namespace ByteHop.ViewModels;

/// <summary>A language the user interface offers.</summary>
public sealed record LanguageOption(string Code, string Name)
{
    public override string ToString() => Name;
}

/// <summary>What others may do on this device, and how it presents itself. Every change is saved at once.</summary>
public sealed partial class SettingsViewModel : ViewModelBase
{
    private readonly Device _device;
    private readonly SettingsStore _store;
    private CancellationTokenSource? _renameDelay;
    private bool _loading = true;

    public SettingsViewModel(Device device, SettingsStore store)
    {
        _device = device;
        _store = store;
        var s = device.Settings;
        AllowPush = s.AllowPush;
        AllowDelete = s.AllowDelete;
        AutomaticMode = !s.ConfirmEach;
        ShowThumbnails = s.ShowThumbnails;
        DeleteModeMinutes = s.DeleteModeMinutes;
        SelectedDeviceLimit = DeviceSettings.ListedDeviceChoices.Contains(s.ListedDeviceLimit)
            ? s.ListedDeviceLimit
            : DeviceSettings.ListedDeviceChoices.First(choice => choice >= s.ListedDeviceLimit);
        CustomName = s.CustomName is null ? string.Empty : DeviceName.Limit(s.CustomName);
        SelectedLanguage = s.Language == "en" ? Languages[1] : Languages[0];
        Updates = new UpdatesViewModel(device, store, AppHost.Updater);
        _loading = false;
    }

    /// <summary>Raised when the device name shown to others changed.</summary>
    public event EventHandler? NameChanged;

    public event EventHandler? OpenTrashRequested;

    public event EventHandler? OpenUpdatesRequested;

    public IReadOnlyList<LanguageOption> Languages { get; } =
        [new LanguageOption("de", "Deutsch"), new LanguageOption("en", "English")];

    /// <summary>Version and updates.</summary>
    public UpdatesViewModel Updates { get; }

    /// <summary>Shown in the empty name box: the name the device has as long as no own one is set.</summary>
    public string GeneratedName => _device.Settings.GeneratedName;

    [ObservableProperty] public partial bool AllowPush { get; set; }

    [ObservableProperty] public partial bool AllowDelete { get; set; }

    /// <summary>Others may fetch, upload and delete without asking; the setting stores the opposite.</summary>
    [ObservableProperty] public partial bool AutomaticMode { get; set; }

    [ObservableProperty] public partial bool ShowThumbnails { get; set; }

    /// <summary>Previews exist on computers only; phones have no such setting.</summary>
    public bool IsComputer => _device is DesktopDevice;

    [ObservableProperty] public partial decimal? DeleteModeMinutes { get; set; }

    /// <summary>How many devices the list of nearby devices holds at most.</summary>
    public IReadOnlyList<int> DeviceLimits { get; } = DeviceSettings.ListedDeviceChoices;

    [ObservableProperty] public partial int SelectedDeviceLimit { get; set; }

    [ObservableProperty] public partial string CustomName { get; set; }

    [ObservableProperty] public partial LanguageOption SelectedLanguage { get; set; }

    /// <summary>Phones (narrow windows) reach the trash from here, as there is no tab for it.</summary>
    [ObservableProperty] public partial bool ShowTrashEntry { get; set; }

    /// <summary>Phones reach the updates from here as well; nowhere without an updater.</summary>
    [ObservableProperty] public partial bool ShowUpdatesEntry { get; set; }

    /// <summary>"3 Einträge · 12,4 MB".</summary>
    [ObservableProperty] public partial string TrashSummary { get; set; } = string.Empty;

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void OpenTrash() => OpenTrashRequested?.Invoke(this, EventArgs.Empty);

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void OpenUpdates() => OpenUpdatesRequested?.Invoke(this, EventArgs.Empty);

    partial void OnAllowPushChanged(bool value) => SavePermission(s => s.AllowPush = value);

    partial void OnAllowDeleteChanged(bool value) => SavePermission(s => s.AllowDelete = value);

    partial void OnAutomaticModeChanged(bool value) => SavePermission(s => s.ConfirmEach = !value);

    /// <summary>Saves, and tells a connected device right away what it may do now.</summary>
    private void SavePermission(Action<DeviceSettings> change)
    {
        if (_loading)
        {
            return;
        }

        Save(change);
        _ = _device.PublishPermissionsAsync();
    }

    partial void OnShowThumbnailsChanged(bool value) => Save(s => s.ShowThumbnails = value);

    partial void OnDeleteModeMinutesChanged(decimal? value) =>
        Save(s => s.DeleteModeMinutes = (int)Math.Clamp(value ?? 5, DeviceSettings.MinDeleteModeMinutes,
            DeviceSettings.MaxDeleteModeMinutes));

    partial void OnSelectedDeviceLimitChanged(int value) => Save(s => s.MaxListedDevices = value);

    partial void OnSelectedLanguageChanged(LanguageOption value)
    {
        Save(s => s.Language = value.Code);
        Loc.SetLanguage(value.Code);
    }

    partial void OnCustomNameChanged(string value)
    {
        if (_loading)
        {
            return;
        }

        Save(s => s.CustomName = string.IsNullOrWhiteSpace(value) ? null : DeviceName.Limit(value));
        NameChanged?.Invoke(this, EventArgs.Empty);
        _ = AnnounceNewNameAsync();
    }

    /// <summary>Waits until the user stops typing, then announces the new name in the network.</summary>
    private async Task AnnounceNewNameAsync()
    {
        _renameDelay?.Cancel();
        var delay = _renameDelay = new CancellationTokenSource();
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(1), delay.Token);
            await _device.RefreshAnnouncementAsync(delay.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (System.Net.Sockets.SocketException)
        {
            // The device list shows that discovery is not running.
        }
    }

    private void Save(Action<DeviceSettings> change)
    {
        if (_loading)
        {
            return;
        }

        change(_device.Settings);
        _store.Save(_device.Settings);
    }
}
