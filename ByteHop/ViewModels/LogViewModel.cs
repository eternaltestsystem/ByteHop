using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ByteHop.Core.Activity;
using ByteHop.Core.Devices;
using ByteHop.Core.Files;
using ByteHop.Core.Sessions;
using ByteHop.Localization;

namespace ByteHop.ViewModels;

/// <summary>One choice of a filter list, such as "Herunterladen" for the action.</summary>
public sealed class FilterOption<T>(Func<string> label, T value)
{
    /// <summary>Read each time, so it follows a change of language.</summary>
    public string Label => label();

    public T Value { get; } = value;

    public override string ToString() => Label;
}

/// <summary>A page size button: 25, 50, 100 or all.</summary>
public sealed partial class PageSizeOption : ObservableObject
{
    private readonly Func<string> _label;

    public PageSizeOption(Func<string> label, int? size)
    {
        _label = label;
        Size = size;
    }

    /// <summary>Read each time, so it follows a change of language.</summary>
    public string Label => _label();

    /// <summary>Entries per page; <c>null</c> for all.</summary>
    public int? Size { get; }

    [ObservableProperty] public partial bool IsSelected { get; set; }
}

/// <summary>One card of the session list, or the card for all sessions.</summary>
public sealed class LogSessionItemViewModel
{
    /// <summary>The card "Alle Sitzungen".</summary>
    public LogSessionItemViewModel(int sessions, int actions)
    {
        IsAll = true;
        Title = Loc.T("Alle Sitzungen");
        Machine = sessions == 1 ? Loc.T("1 Sitzung") : Loc.F("{0} Sitzungen", sessions);
        CountText = Actions(actions);
    }

    public LogSessionItemViewModel(ActivitySessionSummary summary, bool isRunning)
    {
        var s = summary.Session;
        Session = s;
        IsRunning = isRunning;
        Title = s.PeerName;
        Machine = string.IsNullOrEmpty(s.PeerMachine) ? s.PeerPlatform : $"{s.PeerMachine} · {s.PeerPlatform}";
        WhenText = When(s.Start.ToLocalTime(), s.End?.ToLocalTime());
        CountText = Actions(summary.ActionCount);
        IsAttempt = !s.Connected;
        OutcomeText = !s.Connected ? Loc.F("Nicht verbunden · {0}", LogTexts.Detail(ActivityAction.Connect, s.EndReason, s.PeerName))
            : isRunning ? Loc.T("Läuft gerade")
            : LogTexts.Mode(s.Mode, s.IsInitiator);
    }

    /// <summary><c>null</c> for the card of all sessions.</summary>
    public ActivitySession? Session { get; }

    public string? Id => Session?.Id;

    /// <summary>The card for the log across all sessions; it has a colour of its own.</summary>
    public bool IsAll { get; }

    public string Title { get; }

    public string Machine { get; }

    public string? WhenText { get; }

    public string CountText { get; }

    public string? OutcomeText { get; }

    /// <summary>A request that ended without a session, such as a refused code.</summary>
    public bool IsAttempt { get; }

    public bool IsRunning { get; }

    private static string Actions(int count) => count == 1 ? Loc.T("1 Aktion") : Loc.F("{0} Aktionen", count);

    private static string When(DateTimeOffset start, DateTimeOffset? end)
    {
        var day = LogTexts.Day(start);
        if (end is not { } e)
        {
            return $"{day}, {start:HH:mm}";
        }

        var minutes = (int)Math.Round((e - start).TotalMinutes);
        return minutes < 1 ? $"{day}, {start:HH:mm}" : Loc.F("{0}, {1:HH:mm} · {2} Min.", day, start, minutes);
    }
}

/// <summary>One line of the log table.</summary>
public sealed class LogEntryItemViewModel
{
    public LogEntryItemViewModel(ActivityEntry entry, ActivitySession? session, bool showPeer)
    {
        Entry = entry;
        Session = session;
        var time = entry.Time.ToLocalTime();
        TimeText = time.ToString("HH:mm:ss");
        DateText = LogTexts.Day(time);
        ActionText = LogTexts.Action(entry.Action);
        var peer = session?.PeerName ?? Loc.T("dem anderen Gerät");
        var detail = entry.Action == ActivityAction.Connect && entry.Result == ActivityResult.Success
            ? LogTexts.Mode(entry.Detail, entry.Direction == ActivityDirection.Outgoing)
            : LogTexts.Detail(entry.Action, entry.Detail, peer);
        HasFile = entry.Name is not null;
        if (HasFile)
        {
            Name = FileNames.ForDisplay(entry.Name!);
        }
        else
        {
            // Without a file the column says what happened, such as "Für 5 Min. eingeschaltet".
            Name = detail.Length > 0 ? char.ToUpper(detail[0], Loc.Culture) + detail[1..] : LogTexts.WithoutFile(entry.Action);
            detail = string.Empty;
        }

        DirectionText = entry.Direction == ActivityDirection.Outgoing ? Loc.T("ausgehend") : Loc.T("eingehend");
        DirectionHint = LogTexts.DirectionHint(entry, peer);
        ResultText = LogTexts.Result(entry.Result);
        IsSuccess = entry.Result == ActivityResult.Success;
        IsProblem = entry.Result is ActivityResult.Rejected or ActivityResult.Failed;
        IsNeutral = !IsSuccess && !IsProblem;
        var size = entry.Size > 0 ? EntryItemViewModel.FormatSize(entry.Size) : null;
        DetailText = string.Join(" · ", new[] { showPeer ? session?.PeerName : null, size, detail }
            .Where(t => !string.IsNullOrEmpty(t)));
    }

    public ActivityEntry Entry { get; }

    /// <summary>The connection of the entry; null if the log no longer has it.</summary>
    public ActivitySession? Session { get; }

    public string TimeText { get; }

    public string DateText { get; }

    public string ActionText { get; }

    public string Name { get; }

    public bool HasFile { get; }

    public string DirectionText { get; }

    /// <summary>"RedOwlLake lädt von diesem Gerät herunter".</summary>
    public string DirectionHint { get; }

    public string ResultText { get; }

    public bool IsSuccess { get; }

    public bool IsProblem { get; }

    public bool IsNeutral { get; }

    /// <summary>Partner (in the view of all sessions), size and the reason, such as "von dir abgelehnt".</summary>
    public string DetailText { get; }

    public bool HasDetail => DetailText.Length > 0;

    /// <summary>The detail after the direction on phones, with its separator.</summary>
    public string NarrowSuffix => HasDetail ? $"· {DetailText}" : string.Empty;
}

/// <summary>The activity log: sessions on the left, their actions with filters and pages on the right.</summary>
public sealed partial class LogViewModel : ViewModelBase
{
    private readonly FilterOption<string?> _allPeers = new(() => Loc.T("Alle Geräte"), null);

    private readonly Device _device;
    private readonly MainViewModel _main;
    private readonly DispatcherTimer _refreshDelay;
    private Dictionary<string, ActivitySession> _sessionsById = new();
    private bool _updating;

    public LogViewModel(Device device, MainViewModel main)
    {
        _device = device;
        _main = main;
        _updating = true; // the filters below are set before there is anything to query
        PageSizes = [new(() => "25", 25), new(() => "50", 50), new(() => "100", 100), new(() => Loc.T("Alle"), null)];
        PageSizes[0].IsSelected = true;
        SelectedAction = Actions[0];
        SelectedResult = Results[0];
        SelectedRange = Ranges[0];
        Peers.Add(_allPeers);
        SelectedPeer = _allPeers;

        // During a transfer every file adds an entry; one refresh for a burst is enough.
        _refreshDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _refreshDelay.Tick += (_, _) =>
        {
            _refreshDelay.Stop();
            Refresh();
        };
        device.Log.Changed += (_, _) => Dispatcher.UIThread.Post(() => _refreshDelay.Start());
        Refresh();
    }

    public ObservableCollection<LogSessionItemViewModel> Sessions { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAllSessions), nameof(DeleteLabel), nameof(Heading), nameof(FilterSummary))]
    [NotifyCanExecuteChangedFor(nameof(DeleteCommand))]
    public partial LogSessionItemViewModel? SelectedSession { get; set; }

    public bool IsAllSessions => SelectedSession?.Session is null;

    /// <summary>What the table shows: "Alle Sitzungen" or "Sitzung mit RedOwl · Pixel 8 · Heute, 13:11".</summary>
    public string Heading => SelectedSession is { Session: not null } item
        ? Loc.F("Sitzung mit {0} · {1} · {2}", item.Title, item.Machine, item.WhenText)
        : Loc.T("Alle Sitzungen");

    public string DeleteLabel => IsAllSessions ? Loc.T("Protokoll leeren") : Loc.T("Sitzung löschen");

    /// <summary>For the folded filters on phones: the session shown and how many filters narrow it, such as "RedOwl · 2 Filter".</summary>
    public string FilterSummary
    {
        get
        {
            var count = (string.IsNullOrWhiteSpace(SearchText) ? 0 : 1)
                        + (ReferenceEquals(SelectedAction, Actions[0]) ? 0 : 1)
                        + (ReferenceEquals(SelectedResult, Results[0]) ? 0 : 1)
                        + (ReferenceEquals(SelectedRange, Ranges[0]) ? 0 : 1)
                        + (IsAllSessions && SelectedPeer is { Value: not null } ? 1 : 0);
            var title = SelectedSession?.Title ?? Loc.T("Alle Sitzungen");
            return count == 0 ? title : Loc.F("{0} · {1} Filter", title, count);
        }
    }

    public IReadOnlyList<FilterOption<ActivityAction[]?>> Actions { get; } =
    [
        new(() => Loc.T("Alle Aktionen"), null),
        new(() => Loc.T("Herunterladen"), [ActivityAction.Pull]),
        new(() => Loc.T("Hochladen"), [ActivityAction.Push]),
        new(() => Loc.T("Löschen"), [ActivityAction.Delete]),
        new(() => Loc.T("Löschmodus"), [ActivityAction.DeleteMode]),
        new(() => Loc.T("Verbindung"), [ActivityAction.Connect, ActivityAction.Disconnect, ActivityAction.WrongCode]),
    ];

    public IReadOnlyList<FilterOption<ActivityResult?>> Results { get; } =
    [
        new(() => Loc.T("Alle Ergebnisse"), null),
        new(() => Loc.T("Erfolgreich"), ActivityResult.Success),
        new(() => Loc.T("Abgelehnt"), ActivityResult.Rejected),
        new(() => Loc.T("Abgebrochen"), ActivityResult.Cancelled),
        new(() => Loc.T("Übersprungen"), ActivityResult.Skipped),
        new(() => Loc.T("Fehlgeschlagen"), ActivityResult.Failed),
    ];

    public IReadOnlyList<FilterOption<int?>> Ranges { get; } =
    [
        new(() => Loc.T("Gesamter Zeitraum"), null),
        new(() => Loc.T("Heute"), 0),
        new(() => Loc.T("Letzte 7 Tage"), 7),
        new(() => Loc.T("Letzte 30 Tage"), 30),
    ];

    /// <summary>Every device that appears in the log, by its id.</summary>
    public ObservableCollection<FilterOption<string?>> Peers { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilterSummary))]
    public partial FilterOption<ActivityAction[]?> SelectedAction { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilterSummary))]
    public partial FilterOption<ActivityResult?> SelectedResult { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilterSummary))]
    public partial FilterOption<int?> SelectedRange { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilterSummary))]
    public partial FilterOption<string?>? SelectedPeer { get; set; }

    /// <summary>Part of a file name; % and _ work as in SQL LIKE.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilterSummary))]
    public partial string SearchText { get; set; } = string.Empty;

    public PageSizeOption[] PageSizes { get; }

    public ObservableCollection<LogEntryItemViewModel> Entries { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PreviousPageCommand), nameof(NextPageCommand))]
    public partial int PageIndex { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextPageCommand))]
    public partial int Total { get; set; }

    /// <summary>"1–25 von 120".</summary>
    [ObservableProperty] public partial string RangeText { get; set; } = string.Empty;

    [ObservableProperty] public partial bool IsEmpty { get; set; }

    [ObservableProperty] public partial string EmptyText { get; set; } = string.Empty;

    private int? PageSize => PageSizes.First(p => p.IsSelected).Size;

    private bool CanGoBack => PageIndex > 0;

    private bool CanGoOn => PageSize is { } size && (PageIndex + 1) * size < Total;

    private bool CanDelete => SelectedSession is not { IsRunning: true };

    partial void OnSelectedSessionChanged(LogSessionItemViewModel? value) => FirstPage();

    partial void OnSelectedActionChanged(FilterOption<ActivityAction[]?> value) => FirstPage();

    partial void OnSelectedResultChanged(FilterOption<ActivityResult?> value) => FirstPage();

    partial void OnSelectedRangeChanged(FilterOption<int?> value) => FirstPage();

    partial void OnSelectedPeerChanged(FilterOption<string?>? value) => FirstPage();

    partial void OnSearchTextChanged(string value) => FirstPage();

    [RelayCommand]
    private void SetPageSize(PageSizeOption option)
    {
        foreach (var p in PageSizes)
        {
            p.IsSelected = ReferenceEquals(p, option);
        }

        FirstPage();
    }

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void PreviousPage()
    {
        PageIndex--;
        Query();
    }

    [RelayCommand(CanExecute = nameof(CanGoOn))]
    private void NextPage()
    {
        PageIndex++;
        Query();
    }

    /// <summary>Deletes the selected session, or empties the whole log; asks first.</summary>
    [RelayCommand(CanExecute = nameof(CanDelete))]
    private void Delete()
    {
        if (SelectedSession?.Session is { } session)
        {
            _main.ShowDialog(new ConfirmViewModel(Loc.T("Sitzung löschen?"),
                Loc.F("Die Sitzung mit {0} vom {1} verschwindet mit allen Aktionen aus dem Protokoll. Das lässt sich nicht rückgängig machen.", session.PeerName, LogTexts.Day(session.Start.ToLocalTime())),
                Loc.T("Sitzung löschen"), () =>
                {
                    _device.Log.DeleteSession(session.Id);
                    return System.Threading.Tasks.Task.CompletedTask;
                }, _main));
            return;
        }

        _main.ShowDialog(new ConfirmViewModel(Loc.T("Protokoll leeren?"),
            Loc.T("Alle Sitzungen verschwinden mit allen Aktionen aus dem Protokoll. Eine Verbindung, die gerade läuft, bleibt stehen. Das lässt sich nicht rückgängig machen."),
            Loc.T("Protokoll leeren"), () =>
            {
                _device.Log.Clear();
                return System.Threading.Tasks.Task.CompletedTask;
            }, _main));
    }

    /// <summary>Everything about one entry, in an overlay.</summary>
    [RelayCommand]
    private void ShowDetails(LogEntryItemViewModel item) =>
        _main.ShowDialog(new LogDetailsViewModel(item.Entry, item.Session, _main));

    /// <summary>Reads sessions and entries again, keeping the selection.</summary>
    public void Refresh()
    {
        var summaries = _device.Log.Sessions();
        _sessionsById = summaries.ToDictionary(s => s.Session.Id, s => s.Session);
        var selectedId = SelectedSession?.Id;
        var selectedPeer = SelectedPeer?.Value;

        _updating = true;
        Sessions.Clear();
        Sessions.Add(new LogSessionItemViewModel(summaries.Count, summaries.Sum(s => s.ActionCount)));
        foreach (var summary in summaries)
        {
            Sessions.Add(new LogSessionItemViewModel(summary, _device.Log.IsRunning(summary.Session.Id)));
        }

        Peers.Clear();
        Peers.Add(_allPeers);
        foreach (var peer in summaries.Select(s => s.Session).GroupBy(s => s.PeerId))
        {
            var latest = peer.First(); // newest first
            var label = string.IsNullOrEmpty(latest.PeerMachine) ? latest.PeerName : $"{latest.PeerName} ({latest.PeerMachine})";
            Peers.Add(new FilterOption<string?>(() => label, peer.Key));
        }

        var stillThere = selectedId is not null && Sessions.Any(s => s.Id == selectedId);
        SelectedSession = Sessions.FirstOrDefault(s => s.Id == selectedId) ?? Sessions[0];
        SelectedPeer = Peers.FirstOrDefault(p => p.Value == selectedPeer) ?? _allPeers;
        _updating = false;
        if (selectedId is not null && !stillThere)
        {
            PageIndex = 0;
        }

        Query();
    }

    private void FirstPage()
    {
        if (_updating)
        {
            return;
        }

        PageIndex = 0;
        Query();
    }

    private void Query()
    {
        var filter = new ActivityFilter
        {
            SessionId = SelectedSession?.Id,
            PeerId = IsAllSessions ? SelectedPeer?.Value : null,
            Actions = SelectedAction.Value,
            Results = SelectedResult.Value is { } result ? [result] : null,
            NameContains = string.IsNullOrWhiteSpace(SearchText) ? null : SearchText.Trim(),
            Since = SelectedRange.Value is { } days ? Since(days) : null,
        };

        var size = PageSize;
        var (items, total) = _device.Log.Query(filter, PageIndex * (size ?? 0), size);
        if (items.Count == 0 && total > 0 && PageIndex > 0)
        {
            // The page ran empty, for example after deleting: show the last one with entries.
            PageIndex = size is { } s ? (total - 1) / s : 0;
            (items, total) = _device.Log.Query(filter, PageIndex * (size ?? 0), size);
        }

        Entries.Clear();
        foreach (var entry in items)
        {
            Entries.Add(new LogEntryItemViewModel(entry, _sessionsById.GetValueOrDefault(entry.SessionId), IsAllSessions));
        }

        Total = total;
        var first = PageIndex * (size ?? 0);
        RangeText = total == 0 ? Loc.T("Keine Einträge") : Loc.F("{0}–{1} von {2}", first + 1, first + items.Count, total);
        IsEmpty = total == 0;
        EmptyText = _sessionsById.Count == 0
            ? Loc.T("Noch keine Einträge. Sobald sich ein Gerät verbindet, steht hier jede Sitzung mit allen Aktionen.")
            : Loc.T("Keine Aktion passt zu den Filtern.");
    }

    /// <summary>Local midnight today, minus whole days before it.</summary>
    private DateTimeOffset Since(int days)
    {
        var today = _device.Log.Now.ToLocalTime().Date;
        return new DateTimeOffset(today.AddDays(-Math.Max(0, days - 1)), TimeZoneInfo.Local.GetUtcOffset(today));
    }
}

/// <summary>The words for what the log stores as codes.</summary>
public static class LogTexts
{
    /// <summary>"Heute", "Gestern" or "20.12.2026".</summary>
    public static string Day(DateTimeOffset localTime)
    {
        var today = DateTime.Now.Date;
        return localTime.Date == today ? Loc.T("Heute")
            : localTime.Date == today.AddDays(-1) ? Loc.T("Gestern")
            : Loc.Date(localTime);
    }

    public static string Action(ActivityAction action) => action switch
    {
        ActivityAction.Connect => Loc.T("Verbinden"),
        ActivityAction.Disconnect => Loc.T("Trennen"),
        ActivityAction.Pull => Loc.T("Herunterladen"),
        ActivityAction.Push => Loc.T("Hochladen"),
        ActivityAction.Delete => Loc.T("Löschen"),
        ActivityAction.DeleteMode => Loc.T("Löschmodus"),
        ActivityAction.WrongCode => Loc.T("Falscher Code"),
        _ => action.ToString(),
    };

    public static string Result(ActivityResult result) => result switch
    {
        ActivityResult.Success => Loc.T("Erfolgreich"),
        ActivityResult.Rejected => Loc.T("Abgelehnt"),
        ActivityResult.Cancelled => Loc.T("Abgebrochen"),
        ActivityResult.Skipped => Loc.T("Übersprungen"),
        ActivityResult.Failed => Loc.T("Fehlgeschlagen"),
        _ => result.ToString(),
    };

    /// <summary>The file column of an action without a file.</summary>
    public static string WithoutFile(ActivityAction action) => action switch
    {
        ActivityAction.Connect or ActivityAction.Disconnect or ActivityAction.WrongCode => Loc.T("Verbindung"),
        ActivityAction.DeleteMode => Loc.T("Löschmodus"),
        _ => "–",
    };

    public static string DirectionHint(ActivityEntry entry, string peer)
    {
        var outgoing = entry.Direction == ActivityDirection.Outgoing;
        return entry.Action switch
        {
            ActivityAction.Pull => outgoing ? Loc.F("Dieses Gerät lädt von {0} herunter", peer) : Loc.F("{0} lädt von diesem Gerät herunter", peer),
            ActivityAction.Push => outgoing ? Loc.F("Dieses Gerät lädt zu {0} hoch", peer) : Loc.F("{0} lädt zu diesem Gerät hoch", peer),
            ActivityAction.Delete => outgoing ? Loc.F("Dieses Gerät löscht bei {0}", peer) : Loc.F("{0} löscht auf diesem Gerät", peer),
            ActivityAction.DeleteMode => outgoing ? Loc.F("Löschmodus für {0}", peer) : Loc.T("Löschmodus für dieses Gerät"),
            _ => outgoing ? Loc.T("Von diesem Gerät ausgegangen") : Loc.F("Von {0} ausgegangen", peer),
        };
    }

    /// <summary>"Wir sehen uns gegenseitig" and the like, from the stored mode name.</summary>
    public static string Mode(string? mode, bool isInitiator) => mode switch
    {
        nameof(ViewMode.Mutual) => Loc.T("Gegenseitig sichtbar"),
        nameof(ViewMode.OnlyMe) when isInitiator => Loc.T("Nur ich sehe die Freigaben"),
        nameof(ViewMode.OnlyMe) => Loc.T("Nur dein Gegenüber sieht die Freigaben"),
        _ => mode ?? string.Empty,
    };

    /// <summary>The reason or detail stored with an entry, in words; empty if there is nothing to say.</summary>
    public static string Detail(ActivityAction action, string? code, string peer)
    {
        if (string.IsNullOrEmpty(code))
        {
            return string.Empty;
        }

        if (code.StartsWith("on:", StringComparison.Ordinal))
        {
            return Loc.F("für {0} Min. eingeschaltet", code[3..]);
        }

        if (action == ActivityAction.WrongCode)
        {
            var parts = code.Split('/');
            return parts.Length == 2 ? Loc.F("Versuch {0} von {1}", parts[0], parts[1]) : code;
        }

        return code switch
        {
            "off" => Loc.T("beendet"),
            "expired" => Loc.T("abgelaufen"),
            "overwrite" => Loc.T("vorhandene Datei ersetzt"),
            "keep-both" => string.Empty,
            "Withdrawn" => Loc.T("zurückgezogen"),
            "Interrupted" => Loc.T("unterbrochen, lässt sich fortsetzen"),
            "Unreachable" => Loc.T("Gerät nicht erreichbar"),
            nameof(SessionEndReason.Local) => Loc.T("von diesem Gerät getrennt"),
            nameof(SessionEndReason.Remote) => Loc.F("von {0} getrennt", peer),
            nameof(SessionEndReason.Lost) => Loc.T("Verbindung abgebrochen"),
            nameof(ViewMode.Mutual) or nameof(ViewMode.OnlyMe) => string.Empty,
            nameof(DenialReason.RejectedByUser) => Loc.T("nicht bestätigt"),
            nameof(DenialReason.NoAnswer) => Loc.T("keine Antwort"),
            nameof(DenialReason.Busy) => Loc.T("Gerät war beschäftigt"),
            nameof(DenialReason.Expired) => Loc.T("Code abgelaufen"),
            nameof(DenialReason.Locked) => Loc.T("dreimal falscher Code"),
            nameof(DenialReason.PushNotAllowed) => Loc.T("Hochladen nicht erlaubt"),
            nameof(DenialReason.Corrupted) => Loc.T("nicht unverändert angekommen, verworfen"),
            nameof(DenialReason.ChangedDuringTransfer) => Loc.T("während der Übertragung verändert, verworfen"),
            nameof(DenialReason.CancelledByOther) => Loc.T("auf dem anderen Gerät abgebrochen"),
            nameof(DenialReason.DeleteNotAllowed) => Loc.T("Löschen nicht erlaubt"),
            nameof(DenialReason.DeleteModeInactive) => Loc.T("Löschmodus war aus"),
            nameof(DenialReason.ProtectedPath) => Loc.T("geschützt"),
            nameof(DenialReason.OutsideShare) => Loc.T("außerhalb der Freigabe"),
            nameof(DenialReason.ShareRoot) => Loc.T("freigegebener Ordner selbst"),
            nameof(DenialReason.SharesHidden) => Loc.T("Freigaben nicht sichtbar"),
            nameof(DenialReason.NotFound) => Loc.T("nicht gefunden"),
            _ => code,
        };
    }
}
