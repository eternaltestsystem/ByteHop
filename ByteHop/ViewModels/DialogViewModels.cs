using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ByteHop.Core.Devices;
using ByteHop.Core.Files;
using ByteHop.Core.Sessions;
using ByteHop.Localization;

namespace ByteHop.ViewModels;

/// <summary>A file of a transfer exists at the target already: overwrite, skip or keep both.</summary>
public sealed partial class ConflictViewModel : ViewModelBase
{
    private readonly TaskCompletionSource<ConflictDecision?> _result = new();
    private readonly MainViewModel _main;

    public ConflictViewModel(ConflictInfo conflict, string folder, string where, string incomingLabel,
        bool otherConfirmsOverwrite, MainViewModel main)
    {
        _main = main;
        Title = Loc.F("{0} gibt es schon", FileNames.ForDisplay(conflict.Name));
        Subtitle = Loc.F("im Ordner {0} {1}", folder, where);
        ExistingDetail = Describe(conflict.ExistingSize, conflict.ExistingModified);
        IncomingLabel = incomingLabel;
        IncomingDetail = Describe(conflict.IncomingSize, conflict.IncomingModified);
        var stem = Path.GetFileNameWithoutExtension(conflict.Name);
        KeepBothText = Loc.F("Die neue heißt {0} (2){1}.", stem, Path.GetExtension(conflict.Name));
        OtherConfirmsOverwrite = otherConfirmsOverwrite;
    }

    public string Title { get; }

    public string Subtitle { get; }

    public string ExistingDetail { get; }

    public string IncomingLabel { get; }

    public string IncomingDetail { get; }

    public string KeepBothText { get; }

    public bool OtherConfirmsOverwrite { get; }

    [ObservableProperty] public partial bool Overwrite { get; set; }

    [ObservableProperty] public partial bool Skip { get; set; }

    [ObservableProperty] public partial bool KeepBoth { get; set; } = true;

    [ObservableProperty] public partial bool ApplyToAll { get; set; }

    public Task<ConflictDecision?> Result => _result.Task;

    [RelayCommand]
    private void Continue()
    {
        var action = Overwrite ? ConflictAction.Overwrite : Skip ? ConflictAction.Skip : ConflictAction.KeepBoth;
        _main.CloseDialog(this);
        _result.TrySetResult(new ConflictDecision(action, ApplyToAll));
    }

    [RelayCommand]
    private void Cancel()
    {
        _main.CloseDialog(this);
        _result.TrySetResult(null);
    }

    private static string Describe(long size, DateTimeOffset modified) =>
        modified > DateTimeOffset.MinValue
            ? $"{EntryItemViewModel.FormatSize(size)} · {Loc.Date(modified.ToLocalTime())}"
            : EntryItemViewModel.FormatSize(size);
}

/// <summary>One line in a confirmation: a file, or a folder with its number of files.</summary>
public sealed record ApprovalLine(string Name, bool IsFolder, string Detail);

/// <summary>The other device wants to fetch, upload, delete or switch on the delete mode here.</summary>
public sealed partial class ApprovalViewModel : ViewModelBase
{
    private readonly ApprovalRequest _request;
    private readonly MainViewModel _main;
    private readonly DispatcherTimer _timer;

    public ApprovalViewModel(ApprovalRequest request, string peerName, bool confirmEach, MainViewModel main)
    {
        _request = request;
        _main = main;
        var files = request.Items.Sum(i => i.FileCount);
        var size = request.Items.Sum(i => i.Size);
        var single = request.Items.Count == 1 ? request.Items[0] : null;
        var what = single is { IsFolder: true } ? Loc.T("einen Ordner")
            : single is not null ? Loc.T("eine Datei")
            : Loc.F("{0} Einträge", request.Items.Count);

        (Title, YesLabel, IsDanger) = request.Kind switch
        {
            ApprovalKind.Pull => (Loc.F("{0} möchte {1} herunterladen", peerName, what), Loc.T("Ja, herunterladen lassen"), false),
            ApprovalKind.Push => (Loc.F("{0} möchte {1} hochladen", peerName, what), Loc.T("Ja, hochladen lassen"), false),
            ApprovalKind.Delete => (Loc.F("{0} möchte {1} löschen", peerName, what), Loc.T("Löschen"), true),
            _ => (Loc.F("{0} möchte den Löschmodus einschalten", peerName), Loc.T("Zustimmen"), true),
        };

        Lines = request.Items.Select(i => new ApprovalLine(FileNames.ForDisplay(i.Name), i.IsFolder,
            i.IsFolder ? $"{(i.FileCount == 1 ? Loc.T("1 Datei") : Loc.F("{0} Dateien", i.FileCount))} · {EntryItemViewModel.FormatSize(i.Size)}"
                : EntryItemViewModel.FormatSize(i.Size))).ToList();
        Location = request.Kind switch
        {
            ApprovalKind.Push => Loc.F("nach {0}", FileNames.ForDisplay(request.Location)) + (request.Items.Count > 1
                ? Loc.F(" · zusammen {0} Dateien, {1}", files, EntryItemViewModel.FormatSize(size)) : string.Empty),
            ApprovalKind.Delete => Loc.F("aus {0} · landen 30 Tage im Papierkorb von ByteHop", FileNames.ForDisplay(request.Location)),
            _ => Loc.F("aus deiner Freigabe {0}", FileNames.ForDisplay(request.Location)),
        };

        var minutes = (int)Math.Round(request.DeleteModeDuration.TotalMinutes);
        Note = request.Kind switch
        {
            ApprovalKind.DeleteMode =>
                Loc.F("Für {0} darf {1} Dateien in deinen Freigaben löschen. ", (minutes == 1 ? Loc.T("1 Minute") : Loc.F("{0} Minuten", minutes)), peerName) +
                Loc.T("Systemordner bleiben geschützt.") + (confirmEach
                    ? Loc.T(" Der automatische Modus ist aus: Jede Löschung musst du zusätzlich bestätigen.")
                    : string.Empty) + Loc.T(" Gelöschtes bleibt 30 Tage im Papierkorb."),
            ApprovalKind.Push when request.OverwriteCount > 0 =>
                request.OverwriteCount == 1
                    ? Loc.T("Dabei wird 1 vorhandene Datei ersetzt.")
                    : Loc.F("Dabei werden {0} vorhandene Dateien ersetzt.", request.OverwriteCount),
            _ when Lines.Any(l => l.IsFolder) => Loc.T("Eine Antwort gilt für alle Dateien im Ordner."),
            _ => string.Empty,
        };

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => UpdateCountdown();
        _timer.Start();
        UpdateCountdown();
        request.Finished += (_, _) => Dispatcher.UIThread.Post(Close);
    }

    public string Title { get; }

    public string YesLabel { get; }

    public bool IsDanger { get; }

    public bool IsSafe => !IsDanger;

    public bool IsDeleteMode => _request.Kind == ApprovalKind.DeleteMode;

    public IReadOnlyList<ApprovalLine> Lines { get; }

    public bool HasLines => Lines.Count > 0;

    public string Location { get; }

    public bool HasLocation => !IsDeleteMode;

    public string Note { get; }

    public bool HasNote => Note.Length > 0;

    [ObservableProperty] public partial string Countdown { get; set; } = string.Empty;

    [RelayCommand]
    private void Approve()
    {
        _request.Approve();
        Close();
    }

    [RelayCommand]
    private void Reject()
    {
        _request.Reject();
        Close();
    }

    private void UpdateCountdown() =>
        Countdown = Loc.F("Wird in {0} abgelehnt", FilesViewModel.FormatRemaining(_request.ExpiresAt - DateTimeOffset.UtcNow));

    private void Close()
    {
        _timer.Stop();
        _main.CloseDialog(this);
    }
}

/// <summary>Android: asks for "all files access" so every folder can be shared and receive files.</summary>
public sealed partial class StorageAccessViewModel : ViewModelBase
{
    private readonly Device _device;
    private readonly MainViewModel _main;

    public StorageAccessViewModel(Device device, MainViewModel main)
    {
        _device = device;
        _main = main;
    }

    [RelayCommand]
    private void OpenSettings() => _device.RequestStorageAccess();

    [RelayCommand]
    private void Later() => _main.CloseDialog(this);
}

/// <summary>
/// The app's own folder list for sharing a folder, used where the system dialog cannot offer every
/// folder (Android: not the top level and not Download).
/// </summary>
public sealed partial class FolderBrowserViewModel : ViewModelBase
{
    private readonly Device _device;
    private readonly MainViewModel _main;
    private readonly Action<string> _chosen;

    public FolderBrowserViewModel(Device device, MainViewModel main, Action<string> chosen)
    {
        _device = device;
        _main = main;
        _chosen = chosen;
        ShowRoots();
    }

    public ObservableCollection<EntryItemViewModel> Folders { get; } = new();

    /// <summary>The folder shown, or <c>null</c> while the storage places are listed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Location), nameof(CanChoose))]
    [NotifyCanExecuteChangedFor(nameof(UpCommand), nameof(ChooseCommand))]
    public partial string? Current { get; set; }

    public string Location => Current ?? Loc.T("Speicher wählen");

    public bool CanChoose => Current is not null;

    [ObservableProperty] public partial string? Message { get; set; }

    [RelayCommand]
    private void Open(EntryItemViewModel entry)
    {
        var path = entry.RootPath?.Path ?? Path.Combine(Current!, entry.Name);
        try
        {
            var folders = Directory.EnumerateDirectories(path)
                .Select(p => new DirectoryInfo(p))
                .Where(d => !d.Attributes.HasFlag(FileAttributes.ReparsePoint))
                .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(d => new EntryItemViewModel(d.Name, true))
                .ToList();
            Folders.Clear();
            foreach (var folder in folders)
            {
                Folders.Add(folder);
            }

            Current = path;
            Message = folders.Count == 0 ? Loc.T("Keine Unterordner.") : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Message = Loc.T("Dieser Ordner lässt sich nicht öffnen.");
        }
    }

    [RelayCommand(CanExecute = nameof(CanChoose))]
    private void Up()
    {
        var root = _device.StorageRoots.FirstOrDefault(r => r.Root.Path == Current);
        var parent = Path.GetDirectoryName(Current!);
        if (root is not null || parent is null)
        {
            ShowRoots();
            return;
        }

        Open(new EntryItemViewModel(Path.GetFileName(parent), true, rootPath: new FileRef(parent)));
    }

    [RelayCommand(CanExecute = nameof(CanChoose))]
    private void Choose()
    {
        _main.CloseDialog(this);
        _chosen(Current!);
    }

    [RelayCommand]
    private void Cancel() => _main.CloseDialog(this);

    private void ShowRoots()
    {
        Folders.Clear();
        foreach (var root in _device.StorageRoots)
        {
            Folders.Add(new EntryItemViewModel(LocalPaneViewModel.PlaceName(root), true, rootPath: root.Root,
                rootDetail: root.Root.Path));
        }

        Current = null;
        Message = Folders.Count == 0 ? Loc.T("Kein Speicher gefunden.") : null;
    }
}
