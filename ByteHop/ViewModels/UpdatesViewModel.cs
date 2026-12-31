using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using ByteHop.Core.Devices;
using ByteHop.Core.Settings;
using ByteHop.Localization;
using ByteHop.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ByteHop.ViewModels;

/// <summary>
/// The page "Updates": the installed copy on computers (Velopack) and the app on Android (APK from GitHub).
/// Computers have a tab for it, phones an entry in the settings. A copy started from the build folder has neither.
/// </summary>
public sealed partial class UpdatesViewModel : ViewModelBase
{
    /// <summary>The check at the start must not hold anything up when GitHub does not answer.</summary>
    private static readonly TimeSpan StartCheckTimeout = TimeSpan.FromSeconds(15);

    private readonly Device _device;
    private readonly SettingsStore _store;
    private readonly IAppUpdater? _updater;
    private readonly bool _loading;
    private AppUpdate? _found;
    private Func<string> _status = () => string.Empty;

    public UpdatesViewModel(Device device, SettingsStore store, IAppUpdater? updater)
    {
        _device = device;
        _store = store;
        _updater = updater is { CanUpdate: true } ? updater : null;
        _loading = true;
        AutoUpdate = device.Settings.AutoUpdate;
        _loading = false;
    }

    public bool IsAvailable => _updater is not null;

    /// <summary>On phones the page opens from the settings and shows a way back.</summary>
    [ObservableProperty] public partial bool ShowBack { get; set; }

    public event EventHandler? BackRequested;

    /// <summary>Updating at the start needs no question; on phones Android asks first, so there is no such switch.</summary>
    public bool OffersAutoUpdate => _updater?.InstallsWithoutAsking == true;

    /// <summary>"Version 1.2.0".</summary>
    public string VersionText => Loc.F("Version {0}", _updater?.CurrentVersion ?? "?");

    [ObservableProperty] public partial bool AutoUpdate { get; set; }

    /// <summary>
    /// "ByteHop ist aktuell.", "Version 1.3.0 ist verfügbar." and the like. Put together when read, so the
    /// view built again for another language shows it in that language.
    /// </summary>
    public string Status => _status();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand), nameof(InstallCommand))]
    public partial bool IsBusy { get; set; }

    /// <summary>A newer version was found and can be installed.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    public partial bool CanInstall { get; set; }

    [ObservableProperty] public partial bool IsDownloading { get; set; }

    [ObservableProperty] public partial double DownloadPercent { get; set; }

    /// <summary>
    /// With automatic updates on: looks for a new version once at the start and installs it at once.
    /// <paramref name="notice"/> shows the progress above the page; without internet nothing is shown.
    /// </summary>
    public async Task UpdateAtStartAsync(Action<string?> notice)
    {
        if (_updater is null || !AutoUpdate || !_updater.InstallsWithoutAsking)
        {
            return;
        }

        try
        {
            var update = await _updater.CheckAsync().WaitAsync(StartCheckTimeout);
            if (update is null)
            {
                return;
            }

            await DownloadAndInstallAsync(update,
                percent => notice(Loc.F("ByteHop {0} wird geladen … {1} %", update.Version, percent)));
        }
        catch (Exception e) when (e is AppUpdateException or TimeoutException)
        {
            notice(null);
            SetStatus(() => Loc.T("Das Update hat nicht geklappt. Versuche es später noch einmal."));
        }
    }

    partial void OnAutoUpdateChanged(bool value)
    {
        if (_loading)
        {
            return;
        }

        _device.Settings.AutoUpdate = value;
        _store.Save(_device.Settings);
    }

    private void SetStatus(Func<string> text)
    {
        _status = text;
        OnPropertyChanged(nameof(Status));
    }

    [RelayCommand]
    private void Back() => BackRequested?.Invoke(this, EventArgs.Empty);

    private bool CanCheck() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanCheck))]
    private async Task CheckAsync()
    {
        if (_updater is null)
        {
            return;
        }

        IsBusy = true;
        CanInstall = false;
        SetStatus(() => Loc.T("Suche nach Updates …"));
        try
        {
            _found = await _updater.CheckAsync();
            CanInstall = _found is not null;
            var found = _found;
            SetStatus(() => found is null
                ? Loc.T("ByteHop ist aktuell.")
                : Loc.F("Version {0} ist verfügbar.", found.Version));
        }
        catch (AppUpdateException)
        {
            SetStatus(() => Loc.T("Keine Verbindung zu GitHub. Versuche es später noch einmal."));
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanInstallNow() => CanInstall && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanInstallNow))]
    private async Task InstallAsync()
    {
        if (_found is not { } update)
        {
            return;
        }

        try
        {
            await DownloadAndInstallAsync(update, _ => { });
        }
        catch (AppUpdateException)
        {
            SetStatus(() => Loc.T("Das Update hat nicht geklappt. Versuche es später noch einmal."));
        }
    }

    /// <summary>Says goodbye to a connected device, so it does not wait for a connection that is gone.</summary>
    private async Task DisconnectAsync()
    {
        if (_device.Connections.ActiveSession is not { } session)
        {
            return;
        }

        try
        {
            await session.DisconnectAsync().WaitAsync(TimeSpan.FromSeconds(3));
        }
        catch (TimeoutException)
        {
            // The other device did not confirm the goodbye; the update goes on anyway.
        }
    }

    /// <summary>
    /// Downloads with progress, ends a connection properly, then installs: on computers Velopack closes
    /// ByteHop and starts the new version; on phones Android asks the user and replaces the app.
    /// </summary>
    private async Task DownloadAndInstallAsync(AppUpdate update, Action<int> progress)
    {
        if (!_updater!.EnsureInstallAllowed())
        {
            // The Android settings are open; the button stays for the second try.
            CanInstall = true;
            SetStatus(() => Loc.T("Erlaube ByteHop, Apps zu installieren, und tippe dann noch einmal auf „Jetzt aktualisieren“."));
            return;
        }

        IsBusy = true;
        IsDownloading = true;
        CanInstall = false;
        SetStatus(() => Loc.F("Version {0} wird geladen …", update.Version));
        try
        {
            await _updater.DownloadAsync(update, percent => Dispatcher.UIThread.Post(() =>
            {
                DownloadPercent = percent;
                progress(percent);
            }), CancellationToken.None);
            await DisconnectAsync();
            if (_updater.InstallsWithoutAsking)
            {
                SetStatus(() => Loc.T("ByteHop wird neu gestartet …"));
                _updater.InstallAndRestart(update);
                return;
            }

            _updater.InstallAndRestart(update);
            // Android asks now; whoever cancels can try again without a new download.
            CanInstall = true;
            SetStatus(() => Loc.T("Bestätige jetzt die Installation."));
        }
        finally
        {
            IsBusy = false;
            IsDownloading = false;
        }
    }
}
