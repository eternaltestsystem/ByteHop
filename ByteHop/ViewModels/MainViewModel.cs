using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ByteHop.Core.Devices;
using ByteHop.Core.Sessions;
using ByteHop.Core.Settings;
using ByteHop.Localization;

namespace ByteHop.ViewModels;

/// <summary>One entry of the main navigation.</summary>
public sealed partial class NavItem : ObservableObject
{
    private readonly Func<string> _title;

    public NavItem(Func<string> title, ViewModelBase page, bool showOnPhone = true)
    {
        _title = title;
        Page = page;
        ShowOnPhone = showOnPhone;
    }

    /// <summary>Read each time, so it follows a change of language.</summary>
    public string Title => _title();

    public ViewModelBase Page { get; }

    public bool ShowOnPhone { get; }

    [ObservableProperty] public partial bool IsEnabled { get; set; } = true;

    [ObservableProperty] public partial string? Hint { get; set; }
}

/// <summary>The app shell: navigation, the current page and dialogs shown above it.</summary>
public sealed partial class MainViewModel : ViewModelBase
{
    private static string NotConnectedHint => Loc.T("nicht verbunden");

    private readonly Device _device;
    private readonly NavItem _files;
    private readonly NavItem _trash;
    private readonly NavItem? _updates;
    private readonly NavItem _settings;
    private readonly NavItem _log;
    private readonly DispatcherTimer _purgeTimer;

    private readonly DispatcherTimer _ownDeleteTimer;
    private readonly Stack<ViewModelBase> _covered = new();

    /// <summary>The dialog that is open, shown or not.</summary>
    private ViewModelBase? _open;
    private readonly DispatcherTimer _discoveryRetry = new();

    private bool _startingDiscovery;

    private int _discoveryAttempts;

    public MainViewModel(Device device)
    {
        _device = device;
        var store = new SettingsStore(System.IO.Path.Combine(device.DataDirectory, "settings.json"));

        Devices = new DevicesViewModel(device, this, store);
        Settings = new SettingsViewModel(device, store);
        Shares = new SharesViewModel(device, store, this);
        Log = new LogViewModel(device, this);
        Trash = new TrashViewModel(device, this);

        Files = new FilesViewModel(device, this);
        _files = new NavItem(() => Loc.T("Dateien"), Files, showOnPhone: false)
        {
            IsEnabled = false,
            Hint = NotConnectedHint,
        };

        NavItems = new ObservableCollection<NavItem>
        {
            new(() => Loc.T("Geräte"), Devices),
            _files,
            new(() => Loc.T("Freigaben"), Shares),
            (_log = new NavItem(() => Loc.T("Protokoll"), Log)),
            // Phones have no room for another tab: there the trash opens from the settings.
            (_trash = new NavItem(() => Loc.T("Papierkorb"), Trash, showOnPhone: false)),
        };
        // Likewise the updates; a copy started from the build folder has none.
        if (Settings.Updates.IsAvailable)
        {
            NavItems.Add(_updates = new NavItem(() => Loc.T("Updates"), Settings.Updates, showOnPhone: false));
            Settings.OpenUpdatesRequested += (_, _) => SelectedNavItem = _updates;
            Settings.Updates.BackRequested += (_, _) => OpenSettings();
        }

        NavItems.Add(_settings = new NavItem(() => Loc.T("Einstellungen"), Settings));
        Settings.OpenTrashRequested += (_, _) => SelectedNavItem = _trash;
        Trash.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TrashViewModel.Summary))
            {
                Settings.TrashSummary = Trash.Summary;
            }
        };
        Settings.TrashSummary = Trash.Summary;
        PhoneNavItems = new ObservableCollection<NavItem>(NavItems.Where(item => item.ShowOnPhone));

        SelectedNavItem = NavItems[0];
        DeviceName = device.Name;
        Settings.NameChanged += (_, _) =>
        {
            DeviceName = _device.Name;
            Devices.RefreshNames();
        };

        Loc.LanguageChanged += (_, _) => OnLanguageChanged();
        device.Connections.RequestReceived += (_, request) => Dispatcher.UIThread.Post(() => ShowRequest(request));
        device.Connections.SessionStarted += (_, session) => Dispatcher.UIThread.Post(() => OnSessionStarted(session));
        device.ApprovalRequested += (_, request) => Dispatcher.UIThread.Post(() => ShowApproval(request));
        device.ReturnedToForeground += (_, _) => Dispatcher.UIThread.Post(OnReturnedToForeground);
        device.DeleteModeChanged += (_, _) => Dispatcher.UIThread.Post(UpdateOwnDeleteMode);
        device.StorageAccessChanged += (_, _) => Dispatcher.UIThread.Post(OnStorageAccessChanged);
        _ownDeleteTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _ownDeleteTimer.Tick += (_, _) => UpdateOwnDeleteMode();

        // Trash items after 30 days and broken-off transfers after 7 days go also while the app stays open.
        _purgeTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(1) };
        _purgeTimer.Tick += (_, _) => Task.Run(_device.PurgeExpired);
        _purgeTimer.Start();
        _discoveryRetry.Tick += (_, _) => _ = StartDiscoveryAsync();
    }

    /// <summary>The view builds its dialog host again: on Android it could stay broken after the app was in the background.</summary>
    public event EventHandler? DialogHostReset;

    /// <summary>The other device may delete here right now.</summary>
    [ObservableProperty] public partial bool IsOwnDeleteMode { get; set; }

    /// <summary>"Löschmodus für dieses Gerät – noch 4:32".</summary>
    [ObservableProperty] public partial string OwnDeleteText { get; set; } = string.Empty;

    public ObservableCollection<NavItem> NavItems { get; }

    public ObservableCollection<NavItem> PhoneNavItems { get; }

    public DevicesViewModel Devices { get; }

    public SettingsViewModel Settings { get; }

    public SharesViewModel Shares { get; }

    public FilesViewModel Files { get; }

    public LogViewModel Log { get; }

    public TrashViewModel Trash { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedPhoneNavItem), nameof(ShowPhoneSessionBar))]
    public partial NavItem? SelectedNavItem { get; set; }

    /// <summary>
    /// The phone tabs hold fewer pages than the side menu. Without this, the tabs would reset the
    /// selection to nothing whenever a page outside them is opened, such as the files.
    /// </summary>
    public NavItem? SelectedPhoneNavItem
    {
        get => SelectedNavItem == _trash || (_updates is not null && SelectedNavItem == _updates)
            ? _settings // opened from the settings
            : SelectedNavItem is { } item && PhoneNavItems.Contains(item) ? item : null;
        set
        {
            if (value is not null)
            {
                SelectedNavItem = value;
            }
        }
    }

    /// <summary>A dialog shown above the page, such as connecting with a code.</summary>
    /// <summary>The dialog on screen. While a phone app is in the background it stays as it was.</summary>
    [ObservableProperty] public partial ViewModelBase? Dialog { get; private set; }

    /// <summary>True on narrow screens: bottom tabs instead of the side menu.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPhoneSessionBar))]
    public partial bool IsCompact { get; set; }

    /// <summary>Name of this device, shown in the side menu.</summary>
    [ObservableProperty] public partial string DeviceName { get; set; }

    public ViewModelBase? CurrentPage => SelectedNavItem?.Page;

    /// <summary>The running session, or <c>null</c>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConnected), nameof(SessionLabel), nameof(ShowPhoneSessionBar))]
    [NotifyCanExecuteChangedFor(nameof(DisconnectCommand), nameof(OpenFilesCommand))]
    public partial Session? Session { get; set; }

    public bool IsConnected => Session is not null;

    /// <summary>
    /// On phones the session shows as a bar below the title instead of in the header; not on the log, where
    /// the list needs the room and disconnecting works from the notification.
    /// </summary>
    public bool ShowPhoneSessionBar => IsCompact && IsConnected && SelectedNavItem != _log;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SessionLabel), nameof(OwnDeleteHint))]
    public partial string SessionPeerName { get; set; } = string.Empty;

    /// <summary>Below the delete mode banner: who may delete here.</summary>
    public string OwnDeleteHint =>
        Loc.F("{0} darf in deinen Freigaben löschen. Gelöschtes landet 30 Tage im Papierkorb.", SessionPeerName);

    /// <summary>For example "Verbunden mit RedOwlLake · Wir sehen uns gegenseitig".</summary>
    public string SessionLabel => Session is null ? string.Empty
        : Loc.F("Verbunden mit {0} · {1}", SessionPeerName, ModeLabel(Session));

    /// <summary>A short message above the page, such as a connection that broke off.</summary>
    [ObservableProperty] public partial string? Notice { get; set; }

    [RelayCommand]
    private Task EndOwnDeleteMode() => _device.EndDeleteModeAsync();

    private void UpdateOwnDeleteMode()
    {
        IsOwnDeleteMode = _device.DeleteMode.IsActive;
        OwnDeleteText = Loc.F("Löschmodus für dieses Gerät – noch {0}", FilesViewModel.FormatRemaining(_device.DeleteMode.Remaining));
        if (IsOwnDeleteMode)
        {
            _ownDeleteTimer.Start();
        }
        else
        {
            _ownDeleteTimer.Stop();
        }
    }

    private void ShowApproval(ApprovalRequest request)
    {
        if (request.Answer.IsCompleted)
        {
            return;
        }

        ShowDialog(new ApprovalViewModel(request, Devices.DisplayNameOf(request.Peer), _device.Settings.ConfirmEach, this));
    }

    private void OnStorageAccessChanged()
    {
        if (_device.HasStorageAccess && _open is StorageAccessViewModel dialog)
        {
            CloseDialog(dialog);
        }

        _ = Files.Local.ReloadAsync();
    }

    partial void OnIsCompactChanged(bool value)
    {
        Settings.ShowTrashEntry = value;
        Trash.ShowBack = value;
        Settings.ShowUpdatesEntry = value && _updates is not null;
        Settings.Updates.ShowBack = value;
    }

    /// <summary>The way back from the trash and the updates on phones.</summary>
    public void OpenSettings() => SelectedNavItem = _settings;

    partial void OnSelectedNavItemChanged(NavItem? value)
    {
        OnPropertyChanged(nameof(CurrentPage));
        if (value == _trash)
        {
            Trash.Refresh();
        }
        else if (value == _log)
        {
            Log.Refresh(); // "Heute" may have become "Gestern"
        }

        if (value == _files && Session is not null)
        {
            // Shares or the preview setting may have changed meanwhile.
            _ = Files.Local.ReloadAsync();
            _ = Files.Remote.ReloadAsync();
        }
    }

    /// <summary>Announces this device and starts looking for others.</summary>
    public async Task StartAsync()
    {
        if (!_device.HasStorageAccess)
        {
            ShowDialog(new StorageAccessViewModel(_device, this));
        }

        _ = Settings.Updates.UpdateAtStartAsync(text => Notice = text);
        await StartDiscoveryAsync();
    }

    /// <summary>
    /// Starts the network part, and on failure tries again by itself: on Android the start sometimes
    /// fails with "permission denied" and works a little later. Shown in the device list, so a problem
    /// on a phone is visible without a debugger.
    /// </summary>
    public async Task StartDiscoveryAsync()
    {
        if (_startingDiscovery || _device.Discovery is not null)
        {
            return;
        }

        _startingDiscovery = true;
        _discoveryRetry.Stop();
        try
        {
            await _device.StartDiscoveryAsync();
            _discoveryAttempts = 0;
            Devices.Attach();
        }
        catch (Exception e)
        {
            _discoveryAttempts++;
            Devices.ReportDiscoveryError(e);
            _discoveryRetry.Interval = _discoveryAttempts < 5 ? TimeSpan.FromSeconds(3) : TimeSpan.FromSeconds(15);
            _discoveryRetry.Start();
        }
        finally
        {
            _startingDiscovery = false;
        }
    }

    /// <summary>
    /// On Android a dialog opened while the app was in the background showed only its dimmed backdrop,
    /// and from then on every dialog: there is no drawing surface in the background. So dialogs wait
    /// until the app is back, and the host for them is built anew each time it comes back.
    /// </summary>
    private void OnReturnedToForeground()
    {
        Dialog = null;
        DialogHostReset?.Invoke(this, EventArgs.Empty);
        Dialog = _open;
        _ = StartDiscoveryAsync();
    }

    /// <summary>Puts the open dialog on screen, unless the app is in the background.</summary>
    private void ShowOpenDialog()
    {
        if (_device.IsOnScreen)
        {
            Dialog = _open;
        }
    }

    /// <summary>Shows a dialog; one already open waits underneath and comes back when this one closes.</summary>
    public void ShowDialog(ViewModelBase dialog)
    {
        if (_open is not null && !ReferenceEquals(_open, dialog))
        {
            _covered.Push(_open);
        }

        _open = dialog;
        ShowOpenDialog();
    }

    public void CloseDialog()
    {
        _covered.Clear();
        _open = null;
        ShowOpenDialog();
    }

    /// <summary>
    /// Connecting is over once a session runs, whichever device asked: a connect dialog waiting under the
    /// request, for example "Mit IP-Adresse verbinden", must not come back afterwards.
    /// </summary>
    private void CloseConnectDialogs()
    {
        foreach (var dialog in _covered.Append(_open).OfType<ViewModelBase>()
                     .Where(d => d is ConnectByAddressViewModel or ConnectViewModel).ToList())
        {
            CloseDialog(dialog);
        }
    }

    /// <summary>Closes <paramref name="dialog"/>, also if another one covers it.</summary>
    public void CloseDialog(ViewModelBase dialog)
    {
        if (ReferenceEquals(_open, dialog))
        {
            _open = _covered.Count > 0 ? _covered.Pop() : null;
            ShowOpenDialog();
            return;
        }

        if (_covered.Contains(dialog))
        {
            var rest = _covered.Where(d => !ReferenceEquals(d, dialog)).Reverse().ToList();
            _covered.Clear();
            foreach (var d in rest)
            {
                _covered.Push(d);
            }
        }
    }

    [RelayCommand(CanExecute = nameof(IsConnected))]
    private async Task Disconnect()
    {
        if (Session is { } session)
        {
            await session.DisconnectAsync();
        }
    }

    [RelayCommand]
    private void DismissNotice() => Notice = null;

    /// <summary>
    /// The views are built again for the new language; what view models put together before, such as list
    /// items, is put together here again. A notice already shown stays as it was.
    /// </summary>
    private void OnLanguageChanged()
    {
        if (_files.Hint is not null)
        {
            _files.Hint = NotConnectedHint;
        }

        Trash.Refresh();
        Log.Refresh();
        Shares.RefreshTexts();
        _ = Files.RefreshTextsAsync();
        UpdateOwnDeleteMode();
        OnPropertyChanged(string.Empty);
    }

    /// <summary>On phones the files have no tab of their own; the session bar opens them.</summary>
    [RelayCommand(CanExecute = nameof(IsConnected))]
    private void OpenFiles() => SelectedNavItem = _files;

    private void ShowRequest(IncomingRequest request)
    {
        // The request covers a connect dialog; if it is turned down, the connect dialog comes back.
        var suspicious = Devices.IsSuspicious(request.Peer) || Devices.IsKeyChanged(request.Peer.Id, request.PeerDeviceKey);
        ShowDialog(new IncomingRequestViewModel(request, Devices.DisplayNameOf(request.Peer), suspicious, this));
    }

    private void OnSessionStarted(Session session)
    {
        session.Ended += (_, reason) => Dispatcher.UIThread.Post(() => OnSessionEnded(session, reason));
        SessionPeerName = Devices.DisplayNameOf(session.Peer);
        Devices.PinKey(session);
        CloseConnectDialogs();
        Session = session;
        Notice = null;
        _files.IsEnabled = true;
        _files.Hint = null;
        Devices.ConnectCommand.NotifyCanExecuteChanged();
        Devices.EnterAddressCommand.NotifyCanExecuteChanged();

        if (!session.IsActive)
        {
            OnSessionEnded(session, SessionEndReason.Lost); // ended before this ran
            return;
        }

        _ = Files.AttachAsync(session, SessionPeerName, _device.Name);
    }

    private void OnSessionEnded(Session session, SessionEndReason reason)
    {
        if (!ReferenceEquals(Session, session))
        {
            return;
        }

        Session = null;
        Files.Detach();
        _files.IsEnabled = false;
        _files.Hint = NotConnectedHint;
        Devices.ConnectCommand.NotifyCanExecuteChanged();
        Devices.EnterAddressCommand.NotifyCanExecuteChanged();
        if (SelectedNavItem == _files)
        {
            SelectedNavItem = NavItems[0];
        }

        Notice = reason switch
        {
            SessionEndReason.Remote => Loc.F("{0} hat die Verbindung getrennt.", SessionPeerName),
            SessionEndReason.Lost => Loc.F("Die Verbindung zu {0} ist abgebrochen.", SessionPeerName),
            _ => null,
        };
    }

    /// <summary>Without the peer's name: the bar already starts with it.</summary>
    private static string ModeLabel(Session session) => session.Mode switch
    {
        ViewMode.Mutual => Loc.T("Wir sehen uns gegenseitig"),
        _ when session.IsInitiator => Loc.T("Nur ich sehe die Freigaben"),
        _ => Loc.T("Nur dein Gegenüber sieht die Freigaben"),
    };
}
