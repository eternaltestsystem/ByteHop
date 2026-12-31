using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ByteHop.Core.Connection;
using ByteHop.Core.Devices;
using ByteHop.Core.Discovery;
using ByteHop.Core.Naming;
using ByteHop.Core.Sessions;
using ByteHop.Core.Settings;
using ByteHop.Localization;

namespace ByteHop.ViewModels;

/// <summary>Another device in the list.</summary>
public sealed partial class PeerItemViewModel : ObservableObject
{
    public static string SuspiciousHint => Loc.T("Anderes Gerät mit gleichem Namen.");

    public PeerItemViewModel(Peer peer)
    {
        Peer = peer;
        DisplayName = peer.Name;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Detail), nameof(IsPhone))]
    public partial Peer Peer { get; set; }

    [ObservableProperty] public partial string DisplayName { get; set; }

    [ObservableProperty] public partial bool IsClash { get; set; }

    /// <summary>Uses the display name of another device that was seen before; shown in yellow.</summary>
    [ObservableProperty] public partial bool IsSuspicious { get; set; }

    public bool IsPhone => Peer.Platform is "Android";

    /// <summary>For example "Android · Pixel 8 · 192.168.178.42".</summary>
    public string Detail => string.Join(" · ", new[]
    {
        string.IsNullOrEmpty(Peer.Platform) ? null : Peer.Platform,
        IsClash ? null : Peer.MachineName,
        Peer.Address.ToString(),
    }.Where(part => !string.IsNullOrWhiteSpace(part)));

    partial void OnIsClashChanged(bool value) => OnPropertyChanged(nameof(Detail));
}

/// <summary>The devices found in the local network.</summary>
public sealed partial class DevicesViewModel : ViewModelBase
{
    private readonly Device _device;
    private readonly MainViewModel _main;
    private readonly SettingsStore _store;
    private MdnsServiceDiscovery? _discovery;

    public DevicesViewModel(Device device, MainViewModel main, SettingsStore store)
    {
        _device = device;
        _main = main;
        _store = store;
        _device.DiscoveryRestarted += (_, _) => Dispatcher.UIThread.Post(Attach);
        Peers.CollectionChanged += (_, _) => OnPropertyChanged(nameof(IsEmpty));
    }

    public ObservableCollection<PeerItemViewModel> Peers { get; } = new();

    [ObservableProperty] public partial bool IsSearching { get; set; }

    [ObservableProperty] public partial string? Error { get; set; }

    /// <summary>Which step failed and the system's message, small under <see cref="Error"/>.</summary>
    [ObservableProperty] public partial string? ErrorDetail { get; set; }

    public bool IsEmpty => Peers.Count == 0;

    /// <summary>Follows the device's discovery; called once it runs and again after a restart.</summary>
    public void Attach()
    {
        if (_discovery is not null)
        {
            _discovery.PeerChanged -= OnPeerChanged;
        }

        _discovery = _device.Discovery;
        if (_discovery is null)
        {
            return;
        }

        _discovery.PeerChanged += OnPeerChanged;
        Peers.Clear();
        foreach (var peer in _discovery.Peers)
        {
            Peers.Add(new PeerItemViewModel(peer));
        }

        IsSearching = true;
        Error = null;
        ErrorDetail = null;
        Refresh();
    }

    /// <summary>The name shown for <paramref name="peer"/>, with the machine name where names clash.</summary>
    public string DisplayNameOf(Peer peer) =>
        Peers.FirstOrDefault(item => item.Peer.Id == peer.Id)?.DisplayName ?? peer.Name;

    /// <summary>
    /// Whether <paramref name="peer"/> uses the name of another device, also for a device that asks
    /// to connect without being in the list.
    /// </summary>
    public bool IsSuspicious(Peer peer)
    {
        if (Peers.FirstOrDefault(item => item.Peer.Id == peer.Id) is { } item)
        {
            return item.IsSuspicious;
        }

        var flagged = NameWatch.Check(_device.Settings, _device.Name, [(peer.Id, peer.Name)], out var changed);
        SaveIf(changed);
        return flagged.Contains(peer.Id);
    }

    /// <summary>"Nicht mehr warnen" for this device under its current name.</summary>
    public void AcceptName(PeerItemViewModel item)
    {
        NameWatch.Accept(_device.Settings, item.Peer.Name, item.Peer.Id);
        SaveIf(true);
        Refresh();
    }

    /// <summary>
    /// True if this device id proved another device key at an earlier connection, or none now:
    /// someone copied id and name of a known device.
    /// </summary>
    public bool IsKeyChanged(string deviceId, byte[]? key) =>
        DeviceKeyPins.Check(_device.Settings, deviceId, key) == DeviceKeyStatus.Changed;

    /// <summary>"Nicht mehr warnen" after a changed key: the key shown now counts from here on.</summary>
    public void AcceptKey(string deviceId, byte[]? key)
    {
        DeviceKeyPins.Accept(_device.Settings, deviceId, key);
        SaveIf(true);
    }

    /// <summary>Remembers the key of a device at its first session, to recognise it later.</summary>
    public void PinKey(Session session) =>
        SaveIf(DeviceKeyPins.PinIfNew(_device.Settings, session.Peer.Id, session.PeerDeviceKey));

    /// <summary>Checks the names again, for example after this device got another name.</summary>
    public void RefreshNames() => Refresh();

    public void ReportDiscoveryError(Exception error)
    {
        IsSearching = false;
        Error = Loc.T("Die Gerätesuche ließ sich nicht starten.");
        ErrorDetail = error is NetworkStartException network
            ? $"{StepName(network.Step)}: {error.InnerException?.Message} ({network.NativeErrorCode})"
            : $"{error.GetType().Name}: {error.Message}";
    }

    private static string StepName(NetworkStep step) => step switch
    {
        NetworkStep.Listen => Loc.T("Port für Verbindungen"),
        NetworkStep.OpenSocket => Loc.T("Netzwerkzugang"),
        NetworkStep.Bind => "Port 5353",
        NetworkStep.JoinGroup => "Multicast",
        _ => Loc.T("Ankündigung"),
    };

    [RelayCommand]
    private Task RetryDiscovery() => _main.StartDiscoveryAsync();

    /// <summary>Only one session at a time: no new connection while one runs.</summary>
    private bool CanConnect(PeerItemViewModel? item) => !_main.IsConnected;

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private void Connect(PeerItemViewModel item) => _main.ShowDialog(new ConnectViewModel(_device, item, _main));

    private bool CanEnterAddress() => !_main.IsConnected;

    [RelayCommand(CanExecute = nameof(CanEnterAddress))]
    private void EnterAddress() => _main.ShowDialog(new ConnectByAddressViewModel(_device, _main));

    private void OnPeerChanged(object? sender, PeerChange change) =>
        Dispatcher.UIThread.Post(() => Apply(change));

    private void Apply(PeerChange change)
    {
        var existing = Peers.FirstOrDefault(item => item.Peer.Id == change.Peer.Id);
        switch (change.Kind)
        {
            case PeerChangeKind.Found when existing is null:
                Peers.Add(new PeerItemViewModel(change.Peer));
                break;
            case PeerChangeKind.Found or PeerChangeKind.Updated when existing is not null:
                existing.Peer = change.Peer;
                break;
            case PeerChangeKind.Lost when existing is not null:
                Peers.Remove(existing);
                break;
        }

        Refresh();
    }

    /// <summary>Appends the machine name where two devices, or this one and another, share a name.</summary>
    private void Refresh()
    {
        var all = Peers.Select(item => new NamedDevice(item.Peer.Id, item.Peer.Name, item.Peer.MachineName))
            .Append(new NamedDevice(_device.Settings.DeviceId, _device.Name, _device.MachineName));
        var names = PeerDisplayNames.Build(all);
        var flagged = NameWatch.Check(_device.Settings, _device.Name,
            Peers.Select(item => (item.Peer.Id, item.Peer.Name)), out var changed);
        SaveIf(changed);
        foreach (var item in Peers)
        {
            item.DisplayName = names[item.Peer.Id];
            item.IsClash = item.DisplayName != item.Peer.Name;
            item.IsSuspicious = flagged.Contains(item.Peer.Id);
        }
    }

    private void SaveIf(bool changed)
    {
        if (changed)
        {
            _store.Save(_device.Settings);
        }
    }
}
