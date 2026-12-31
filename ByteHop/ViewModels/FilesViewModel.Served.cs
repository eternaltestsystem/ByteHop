using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using ByteHop.Core.Files;
using ByteHop.Core.Sessions;
using ByteHop.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ByteHop.ViewModels;

/// <summary>
/// Transfers the other device runs with this one: a bar in the files view while they run, and a notification
/// of the system when every file arrived.
/// </summary>
public partial class FilesViewModel
{
    /// <summary>Running ones, in the order they started; the first is shown.</summary>
    private readonly List<ServedTransfer> _served = [];

    private TransferSpeed _servedSpeed = new();
    private long _servedStarted;
    private string? _servedShownId;

    [ObservableProperty] public partial bool IsServing { get; set; }

    /// <summary>Name of the file under way.</summary>
    [ObservableProperty] public partial string ServedTitle { get; set; } = string.Empty;

    /// <summary>For example "62 % · 6,8 MB/s · empfängt von RedOwlLake · Datei 1 von 2".</summary>
    [ObservableProperty] public partial string ServedDetail { get; set; } = string.Empty;

    [ObservableProperty] public partial double ServedPercent { get; set; }

    /// <summary>"„IMG_2041.jpg“ von RedOwlLake empfangen" or "3 Dateien an RedOwlLake gesendet".</summary>
    private static string DoneText(ServedTransfer done)
    {
        var name = FileNames.ForDisplay(done.FileName);
        return (done.Receiving, done.FilesDone == 1) switch
        {
            (true, true) => Loc.F("„{0}“ von {1} empfangen", name, done.PeerName),
            (true, false) => Loc.F("{0} Dateien von {1} empfangen", done.FilesDone, done.PeerName),
            (false, true) => Loc.F("„{0}“ an {1} gesendet", name, done.PeerName),
            (false, false) => Loc.F("{0} Dateien an {1} gesendet", done.FilesDone, done.PeerName),
        };
    }

    private void OnServedTransferChanged(ServedTransfer report)
    {
        var index = _served.FindIndex(s => s.Id == report.Id);
        if (report.State == ServedTransferState.Running)
        {
            if (index >= 0)
            {
                _served[index] = report;
            }
            else
            {
                _served.Add(report);
            }
        }
        else
        {
            if (index >= 0)
            {
                _served.RemoveAt(index);
            }

            if (report.State == ServedTransferState.Completed)
            {
                _device.ShowNotification(Loc.T("Übertragung abgeschlossen"), DoneText(report));
            }
        }

        ShowServed(report);
    }

    private void ShowServed(ServedTransfer report)
    {
        if (_served.FirstOrDefault() is not { } shown)
        {
            IsServing = false;
            _servedShownId = null;
            return;
        }

        if (shown.Id != _servedShownId)
        {
            _servedShownId = shown.Id;
            _servedSpeed = new TransferSpeed();
            _servedStarted = Stopwatch.GetTimestamp();
        }

        var speed = report.Id == shown.Id && _servedSpeed.Add(Stopwatch.GetElapsedTime(_servedStarted), shown.Moved) is { } perSecond
            ? EntryItemViewModel.FormatSpeed(perSecond) + " · "
            : string.Empty;
        ServedPercent = shown.FileSize == 0 ? 100 : 100d * shown.FileDone / shown.FileSize;
        ServedTitle = FileNames.ForDisplay(shown.FileName);
        // Percentage and speed first, so the phone's shortened line still shows them.
        ServedDetail = $"{(int)ServedPercent} % · {speed}"
                       + (shown.Receiving ? Loc.F("empfängt von {0}", shown.PeerName) : Loc.F("sendet an {0}", shown.PeerName))
                       + " · " + Loc.F("Datei {0} von {1}", shown.FileNumber, shown.FileCount);
        IsServing = true;
    }

    /// <summary>Stops the transfer shown; the other device learns that it was stopped here.</summary>
    [RelayCommand]
    private Task CancelServedAsync() =>
        _served.FirstOrDefault() is { } shown ? _device.CancelServedTransferAsync(shown.Id) : Task.CompletedTask;
}
