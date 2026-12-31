using System;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Avalonia.Threading;
using ByteHop.Core.Sessions;
using ByteHop.Localization;

namespace ByteHop.ViewModels;

/// <summary>Another device asks to connect: shows its choice and the code to enter there.</summary>
public sealed partial class IncomingRequestViewModel : ViewModelBase
{
    private readonly IncomingRequest _request;
    private readonly MainViewModel _main;
    private readonly DispatcherTimer _timer;

    public IncomingRequestViewModel(IncomingRequest request, string displayName, bool isSuspicious, MainViewModel main)
    {
        _request = request;
        _main = main;
        DisplayName = displayName;
        IsSuspicious = isSuspicious;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => UpdateStatus();
        _timer.Start();
        UpdateStatus();

        request.WrongCodeEntered += (_, _) => Dispatcher.UIThread.Post(UpdateStatus);
        request.CodeEntered += (_, _) => Dispatcher.UIThread.Post(UpdateStatus);
        request.Finished += (_, outcome) => Dispatcher.UIThread.Post(() => OnFinished(outcome));
    }

    public string DisplayName { get; }

    /// <summary>Asks with the display name of another device that was seen before; shown in yellow.</summary>
    public bool IsSuspicious { get; }

    public string SuspiciousHint => PeerItemViewModel.SuspiciousHint;

    public string Title => Loc.F("{0} möchte sich verbinden", DisplayName);

    public bool IsPhone => _request.Peer.Platform is "Android";

    /// <summary>For example "Windows · DESKTOP-PAPA · 192.168.178.30".</summary>
    public string Detail => string.Join(" · ", new[]
    {
        _request.Peer.Platform, _request.Peer.MachineName, _request.Peer.Address.ToString(),
    }.Where(part => !string.IsNullOrWhiteSpace(part)));

    public string ModeTitle => _request.Mode == ViewMode.Mutual
        ? Loc.T("Wir sehen uns gegenseitig")
        : Loc.T("Nur ich sehe die Freigaben");

    public string ModeDescription => _request.Mode == ViewMode.Mutual
        ? Loc.F("{0} sieht deine Freigaben, du siehst seine.", DisplayName)
        : Loc.F("{0} sieht deine Freigaben, du siehst seine nicht.", DisplayName);

    public string CodeHint => Loc.F("Gib diesen Code auf {0} ein", DisplayName);

    /// <summary>The code in two groups of three, as on the other device's keypad.</summary>
    public string Code => $"{_request.Code[..3]} {_request.Code[3..]}";

    public string CodeForScreenReader => string.Join(' ', _request.Code.ToCharArray());

    [ObservableProperty] public partial string Status { get; set; } = string.Empty;

    /// <summary>The user let the device in; the session starts as soon as the code is entered there.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AcceptCommand))]
    public partial bool IsAccepted { get; set; }

    /// <summary>Set once the request is over without a session; the dialog then only closes.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpen))]
    public partial string? Outcome { get; set; }

    public bool IsOpen => Outcome is null;

    [RelayCommand(CanExecute = nameof(CanAccept))]
    private void Accept()
    {
        _request.Accept();
        IsAccepted = true;
        UpdateStatus();
    }

    private bool CanAccept() => !IsAccepted;

    [RelayCommand]
    private void Reject()
    {
        _request.Reject();
        Close();
    }

    [RelayCommand]
    private void Close()
    {
        _timer.Stop();
        _main.CloseDialog(this);
    }

    private void UpdateStatus()
    {
        var left = _request.ExpiresAt - DateTimeOffset.UtcNow;
        if (left < TimeSpan.Zero)
        {
            left = TimeSpan.Zero;
        }

        if (_request.IsCodeEntered && !IsAccepted)
        {
            Status = Loc.T("Code richtig eingegeben · jetzt annehmen");
            return;
        }

        Status = Loc.F("gültig noch {0}:{1:00} · ", (int)left.TotalMinutes, left.Seconds) +
                 Loc.F("{0} von {1} Fehlversuchen", _request.WrongAttempts, OutgoingConnection.MaxAttempts);
    }

    private void OnFinished(IncomingRequestOutcome outcome)
    {
        _timer.Stop();
        switch (outcome)
        {
            case IncomingRequestOutcome.Accepted:
            case IncomingRequestOutcome.Rejected:
                _main.CloseDialog(this);
                break;
            case IncomingRequestOutcome.Expired:
                Outcome = Loc.T("Der Code ist abgelaufen. Die Anfrage wurde abgelehnt.");
                break;
            case IncomingRequestOutcome.TooManyWrongCodes:
                Outcome = Loc.F("Auf {0} wurde dreimal ein falscher Code eingegeben. ", DisplayName) +
                          Loc.T("Eine neue Anfrage von dort geht erst in 30 Sekunden.");
                break;
            default:
                Outcome = Loc.F("{0} hat die Anfrage zurückgezogen.", DisplayName);
                break;
        }
    }
}
