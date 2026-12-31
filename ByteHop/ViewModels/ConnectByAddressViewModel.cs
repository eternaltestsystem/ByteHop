using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ByteHop.Core.Devices;
using ByteHop.Core.Discovery;
using ByteHop.Core.Sessions;
using ByteHop.Localization;

namespace ByteHop.ViewModels;

/// <summary>
/// Typing in the address of a device that does not show up in the list, for example in a hotspot.
/// After that, connecting goes on as for a device from the list.
/// </summary>
public sealed partial class ConnectByAddressViewModel : ViewModelBase
{
    private readonly Device _device;
    private readonly MainViewModel _main;

    public ConnectByAddressViewModel(Device device, MainViewModel main)
    {
        _device = device;
        _main = main;
        var addresses = device.OwnAddresses();
        OwnAddresses = addresses.Count == 0 ? null : Loc.T("Dieses Gerät: ") + string.Join(", ", addresses);
    }

    /// <summary>
    /// "Dieses Gerät: 192.168.178.23", for typing in on the other device the other way round; read when
    /// the dialog opens, null without a network.
    /// </summary>
    public string? OwnAddresses { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    public partial string Address { get; set; } = string.Empty;

    [ObservableProperty] public partial string? Message { get; set; }

    private bool CanGoOn => !string.IsNullOrWhiteSpace(Address);

    partial void OnAddressChanged(string value) => Message = null;

    [RelayCommand(CanExecute = nameof(CanGoOn))]
    private void Next()
    {
        switch (ManualAddress.TryParse(Address, Device.DefaultPort, out var endpoint))
        {
            case ManualAddressResult.Invalid:
                Message = Loc.T("Das ist keine IP-Adresse. Sie sieht etwa so aus: 192.168.178.23");
                return;
            case ManualAddressResult.NotLocal:
                Message = Loc.T("Nur Adressen aus dem eigenen Netz, etwa 192.168.… oder 10.…");
                return;
        }

        var peer = new PeerItemViewModel(Peer.ForAddress(endpoint.Address, endpoint.Port));
        _main.CloseDialog(this);
        _main.ShowDialog(new ConnectViewModel(_device, peer, _main));
    }

    [RelayCommand]
    private void Cancel() => _main.CloseDialog(this);
}
