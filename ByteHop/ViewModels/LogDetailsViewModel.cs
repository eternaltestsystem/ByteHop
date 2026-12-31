using System;
using System.Collections.Generic;
using ByteHop.Core.Activity;
using ByteHop.Core.Files;
using ByteHop.Localization;
using CommunityToolkit.Mvvm.Input;

namespace ByteHop.ViewModels;

/// <summary>One line of the details: what it is and its value.</summary>
public sealed record LogDetailRow(string Label, string Value);

/// <summary>
/// Everything the log knows about one entry, opened by clicking it: the full file name, direction, result
/// with its reason, and the connection it belongs to with the other device.
/// </summary>
public sealed partial class LogDetailsViewModel : ViewModelBase
{
    private readonly MainViewModel _main;

    public LogDetailsViewModel(ActivityEntry entry, ActivitySession? session, MainViewModel main)
    {
        _main = main;
        var peer = session?.PeerName ?? Loc.T("dem anderen Gerät");
        Title = LogTexts.Action(entry.Action);
        var time = entry.Time.ToLocalTime();
        Subtitle = $"{Loc.Date(time)} {time:HH:mm:ss}";

        Add(Action, Loc.T("Datei"), entry.Name is null ? null : FileNames.ForDisplay(entry.Name));
        Add(Action, Loc.T("Größe"), entry.Size > 0
            ? Loc.F("{0} ({1} Bytes)", EntryItemViewModel.FormatSize(entry.Size), entry.Size.ToString("N0", Loc.Culture))
            : null);
        Add(Action, Loc.T("Gestartet von"), entry.Direction == ActivityDirection.Outgoing ? Loc.T("Dir") : peer);
        var detail = entry.Action == ActivityAction.Connect && entry.Result == ActivityResult.Success
            ? LogTexts.Mode(entry.Detail, entry.Direction == ActivityDirection.Outgoing)
            : LogTexts.Detail(entry.Action, entry.Detail, peer);
        Add(Action, Loc.T("Ergebnis"), detail.Length > 0 ? $"{LogTexts.Result(entry.Result)} – {detail}" : LogTexts.Result(entry.Result));

        if (session is null)
        {
            return;
        }

        Add(Connection, Loc.T("Gerät"), session.PeerName);
        Add(Connection, Loc.T("Rechner"), session.PeerMachine);
        Add(Connection, Loc.T("System"), session.PeerPlatform);
        Add(Connection, Loc.T("Gerätekennung"), session.PeerId);
        // The date only where it is not the day of the entry, which the subtitle already shows
        string At(DateTimeOffset moment) =>
            (moment.Date == time.Date ? "" : Loc.Date(moment) + " ") + moment.ToString("HH:mm:ss");
        var start = session.Start.ToLocalTime();
        Add(Connection, Loc.T("Zeitraum"), session.End?.ToLocalTime() is { } end
            ? $"{At(start)} – {At(end)}"
            : Loc.F("seit {0}", At(start)));
    }

    public string Title { get; }

    /// <summary>Date and time of the entry, to the second.</summary>
    public string Subtitle { get; }

    /// <summary>The entry itself.</summary>
    public List<LogDetailRow> Action { get; } = [];

    /// <summary>The connection the entry belongs to; empty when the log no longer has it.</summary>
    public List<LogDetailRow> Connection { get; } = [];

    public bool HasConnection => Connection.Count > 0;

    private static void Add(List<LogDetailRow> rows, string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            rows.Add(new LogDetailRow(label, value));
        }
    }

    [RelayCommand]
    private void Close() => _main.CloseDialog(this);
}
