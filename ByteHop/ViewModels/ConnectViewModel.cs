using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ByteHop.Core.Devices;
using ByteHop.Core.Sessions;
using ByteHop.Localization;

namespace ByteHop.ViewModels;

/// <summary>
/// Connecting to another device: choose the view mode and send the request, then enter the code the
/// other device shows.
/// </summary>
public sealed partial class ConnectViewModel : ViewModelBase
{
    private static readonly TimeSpan ConsentHintDelay = TimeSpan.FromMilliseconds(600);

    private readonly Device _device;
    private readonly MainViewModel _main;
    private OutgoingConnection? _outgoing;

    public ConnectViewModel(Device device, PeerItemViewModel peer, MainViewModel main)
    {
        _device = device;
        _main = main;
        Peer = peer;
    }

    /// <summary>
    /// The device from the list, or for a typed address first only the address: once it answers the
    /// request, the device with its name, as it is in the list if it is there.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(CodeHint), nameof(ShowWarning), nameof(ConsentHint))]
    public partial PeerItemViewModel Peer { get; set; }

    public string SuspiciousHint => AnsweredInsteadOf is { } chosen
        ? Loc.F("Statt {0} hat dieses Gerät geantwortet.", chosen)
        : PeerItemViewModel.SuspiciousHint;

    /// <summary>
    /// The name of the device chosen in the list, if another device answered at its address. Connecting stays
    /// possible: the device may have been set up anew, or got the address of the other one.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowWarning), nameof(SuspiciousHint))]
    public partial string? AnsweredInsteadOf { get; set; }

    /// <summary>
    /// The device answered the request with another device key than at the first connection: it uses
    /// the id and name of a known device without being it.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowWarning))]
    public partial bool IsKeyChanged { get; set; }

    /// <summary>Yellow with a warning sign: a name seen with another device, or a changed key.</summary>
    public bool ShowWarning => Peer.IsSuspicious || IsKeyChanged || AnsweredInsteadOf is not null;

    public string Title => Loc.F("Mit {0} verbinden", Peer.DisplayName);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Mode), nameof(Mutual))]
    public partial bool OnlyMe { get; set; } = true;

    /// <summary>The opposite of <see cref="OnlyMe"/>, for the second choice.</summary>
    public bool Mutual
    {
        get => !OnlyMe;
        set => OnlyMe = !value;
    }

    public ViewMode Mode => OnlyMe ? ViewMode.OnlyMe : ViewMode.Mutual;

    /// <summary>The request is out and the other device shows the code.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChooseMode), nameof(CodeHint))]
    [NotifyCanExecuteChangedFor(nameof(SendRequestCommand), nameof(ConnectCommand))]
    public partial bool IsWaitingForCode { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChooseMode))]
    [NotifyCanExecuteChangedFor(nameof(SendRequestCommand), nameof(ConnectCommand))]
    public partial bool IsWorking { get; set; }

    public bool CanChooseMode => !IsWaitingForCode && !IsWorking;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand))]
    public partial string Code { get; set; } = string.Empty;

    [ObservableProperty] public partial string? Message { get; set; }

    /// <summary>The code is sent; the other device's user still has to accept.</summary>
    [ObservableProperty] public partial bool IsAwaitingConsent { get; set; }

    public string ConsentHint => Loc.F("Warte, bis {0} die Anfrage annimmt …", Peer.DisplayName);

    public string CodeHint => IsWaitingForCode
        ? Loc.F("{0} zeigt jetzt einen sechsstelligen Code und darüber deine Wahl. ", Peer.DisplayName) +
          Loc.T("Der Code gilt 2 Minuten; nach 3 falschen Versuchen ist die Anfrage beendet.")
        : Loc.F("Nach dem Senden der Anfrage zeigt {0} einen sechsstelligen Code.", Peer.DisplayName);

    private bool CanSend => !IsWaitingForCode && !IsWorking;

    private bool CanConnect => IsWaitingForCode && !IsWorking && Code.Count(char.IsDigit) == 6;

    partial void OnPeerChanged(PeerItemViewModel oldValue, PeerItemViewModel newValue)
    {
        // Null on the first assignment, in the constructor.
        if (oldValue is not null)
        {
            oldValue.PropertyChanged -= OnPeerPropertyChanged;
        }

        newValue.PropertyChanged += OnPeerPropertyChanged;
    }

    private void OnPeerPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PeerItemViewModel.IsSuspicious))
        {
            OnPropertyChanged(nameof(ShowWarning));
        }
    }

    /// <summary>"Nicht mehr warnen": this device may keep its name and key; the yellow goes away.</summary>
    [RelayCommand]
    private void DontWarnAgain()
    {
        if (IsKeyChanged && _outgoing is not null)
        {
            _main.Devices.AcceptKey(Peer.Peer.Id, _outgoing.PeerDeviceKey);
            IsKeyChanged = false;
        }

        _main.Devices.AcceptName(Peer);
        AnsweredInsteadOf = null;
    }

    partial void OnCodeChanged(string value)
    {
        var digits = new string(value.Where(char.IsDigit).Take(6).ToArray());
        if (digits != value)
        {
            Code = digits;
        }
    }

    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task SendRequest()
    {
        IsWorking = true;
        Message = null;
        try
        {
            var outgoing = await _device.ConnectAsync(Peer.Peer, Mode);
            outgoing.Closed += (_, reason) => Dispatcher.UIThread.Post(() => OnClosed(outgoing, reason));
            _outgoing = outgoing;
            if (Peer.Peer.IsAddressOnly || outgoing.Peer.Id != Peer.Peer.Id)
            {
                // Typed in by hand, or another device answered: from now on the dialog shows the one that answered.
                AnsweredInsteadOf = Peer.Peer.IsAddressOnly ? null : Peer.DisplayName;
                Peer = _main.Devices.Peers.FirstOrDefault(item => item.Peer.Id == outgoing.Peer.Id)
                       ?? new PeerItemViewModel(outgoing.Peer) { IsSuspicious = _main.Devices.IsSuspicious(outgoing.Peer) };
            }

            IsKeyChanged = _main.Devices.IsKeyChanged(Peer.Peer.Id, outgoing.PeerDeviceKey);
            Code = string.Empty;
            IsWaitingForCode = true;
        }
        catch (RequestDeniedException denied)
        {
            Message = Describe(denied.Reason);
        }
        catch (IOException)
        {
            Message = Loc.F("{0} ist nicht erreichbar. Ist ByteHop dort geöffnet und im selben WLAN?", Peer.DisplayName);
        }
        catch (InvalidOperationException)
        {
            Message = Loc.T("Dieses Gerät ist schon in einer Sitzung oder verbindet sich gerade.");
        }
        finally
        {
            IsWorking = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private async Task Connect()
    {
        if (_outgoing is not { } outgoing)
        {
            return;
        }

        IsWorking = true;
        Message = null;
        var submit = outgoing.SubmitCodeAsync(Code);
        try
        {
            // Usually accepted already over there; show the hint only when the answer takes a moment.
            if (await Task.WhenAny(submit, Task.Delay(ConsentHintDelay)) != submit)
            {
                IsAwaitingConsent = true;
            }

            var result = await submit;
            switch (result.Kind)
            {
                case CodeResultKind.Accepted:
                    _outgoing = null;
                    _main.CloseDialog(this);
                    break;
                case CodeResultKind.Wrong:
                    Code = string.Empty;
                    Message = result.AttemptsLeft == 1
                        ? Loc.T("Der Code stimmt nicht. Noch 1 Versuch.")
                        : Loc.F("Der Code stimmt nicht. Noch {0} Versuche.", result.AttemptsLeft);
                    break;
                case CodeResultKind.TooManyAttempts:
                    Reset(Loc.T("Dreimal falscher Code: Die Anfrage ist beendet. Eine neue Anfrage geht in 30 Sekunden."));
                    break;
                default:
                    Reset(Describe(result.Reason ?? DenialReason.NoAnswer));
                    break;
            }
        }
        finally
        {
            IsAwaitingConsent = false;
            IsWorking = false;
        }
    }

    [RelayCommand]
    private async Task Cancel()
    {
        var outgoing = _outgoing;
        _outgoing = null;
        _main.CloseDialog(this);
        if (outgoing is not null)
        {
            await outgoing.CancelAsync();
        }
    }

    private void OnClosed(OutgoingConnection outgoing, DenialReason reason)
    {
        if (ReferenceEquals(outgoing, _outgoing) && !IsWorking)
        {
            Reset(Describe(reason));
        }
    }

    private void Reset(string message)
    {
        _outgoing = null;
        IsWaitingForCode = false;
        Code = string.Empty;
        Message = message;
    }

    private string Describe(DenialReason reason) => reason switch
    {
        DenialReason.Busy => Loc.F("{0} ist schon in einer aktiven Sitzung.", Peer.DisplayName),
        DenialReason.RejectedByUser => Loc.F("{0} hat die Anfrage abgelehnt.", Peer.DisplayName),
        DenialReason.Expired => Loc.T("Der Code ist abgelaufen. Sende eine neue Anfrage."),
        DenialReason.Locked => Loc.T("Nach drei falschen Codes ist kurz Pause. Versuche es in 30 Sekunden erneut."),
        _ => Loc.F("{0} antwortet nicht mehr. Sende eine neue Anfrage.", Peer.DisplayName),
    };
}
