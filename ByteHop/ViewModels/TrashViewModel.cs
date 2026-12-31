using System;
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
using ByteHop.Localization;

namespace ByteHop.ViewModels;

/// <summary>One item in the trash.</summary>
public sealed class TrashItemViewModel
{
    public TrashItemViewModel(TrashEntry entry, DateTimeOffset now)
    {
        Entry = entry;
        Name = FileNames.ForDisplay(entry.Name);
        Location = Path.GetDirectoryName(entry.OriginalPath.TrimEnd('/', '\\')) ?? entry.OriginalPath;
        var deleted = entry.DeletedAt.ToLocalTime();
        DeletedText = $"{LogTexts.Day(deleted)}, {deleted:HH:mm}";
        DeletedBy = entry.DeletedBy ?? Loc.T("unbekannt");
        SizeText = EntryItemViewModel.FormatSize(entry.Size);
        var days = (int)Math.Ceiling((entry.ExpiresAt - now).TotalDays);
        RemainingText = days <= 1 ? Loc.T("noch heute") : Loc.F("noch {0} Tage", days);
        IsSoon = days <= 3;
        ExpiresText = Loc.F("Wird am {0} endgültig gelöscht", Loc.Date(entry.ExpiresAt.ToLocalTime()));
    }

    public TrashEntry Entry { get; }

    public string Name { get; }

    /// <summary>The folder it was in.</summary>
    public string Location { get; }

    public string DeletedText { get; }

    /// <summary>"RedOwlLake (Pixel 8)"; "unbekannt" for items from before the trash knew it.</summary>
    public string DeletedBy { get; }

    public string SizeText { get; }

    public string RemainingText { get; }

    public string ExpiresText { get; }

    /// <summary>Three days or less left.</summary>
    public bool IsSoon { get; }

    public bool IsFolder => Entry.IsDirectory;

    public bool IsFile => !Entry.IsDirectory;

    /// <summary>"von RedOwlLake", or "überschrieben von RedOwlLake" for a file replaced by an upload.</summary>
    public string DeletedByText => Entry.Overwritten ? Loc.F("überschrieben von {0}", DeletedBy) : Loc.F("von {0}", DeletedBy);

    /// <summary>The second line on phones: where from, when and by whom.</summary>
    public string NarrowDetail => $"{Location} · {DeletedText} {DeletedByText}";
}

/// <summary>What other devices deleted here; it stays 30 days and can be put back.</summary>
public sealed partial class TrashViewModel : ViewModelBase
{
    private readonly Device _device;
    private readonly MainViewModel _main;

    public TrashViewModel(Device device, MainViewModel main)
    {
        _device = device;
        _main = main;
        device.Trash.Changed += (_, _) => Dispatcher.UIThread.Post(Refresh);
        Refresh();
    }

    public ObservableCollection<TrashItemViewModel> Items { get; } = [];

    [ObservableProperty] public partial bool IsEmpty { get; set; }

    /// <summary>"3 Einträge · 12,4 MB".</summary>
    [ObservableProperty] public partial string Summary { get; set; } = string.Empty;

    /// <summary>The result of the last action, such as where an item went back to.</summary>
    [ObservableProperty] public partial string? Message { get; set; }

    /// <summary>On phones the trash opens from the settings and shows a way back.</summary>
    [ObservableProperty] public partial bool ShowBack { get; set; }

    [NotifyCanExecuteChangedFor(nameof(ClearCommand))]
    [ObservableProperty] public partial bool HasItems { get; set; }

    /// <summary>Removes expired items and reads the trash again; called when the page opens.</summary>
    public void Refresh()
    {
        _device.PurgeTrash();
        var now = DateTimeOffset.UtcNow;
        var entries = _device.Trash.List();
        Items.Clear();
        foreach (var entry in entries)
        {
            Items.Add(new TrashItemViewModel(entry, now));
        }

        IsEmpty = Items.Count == 0;
        HasItems = !IsEmpty;
        var size = entries.Sum(e => e.Size);
        Summary = entries.Count switch
        {
            0 => Loc.T("Leer"),
            1 => Loc.F("1 Eintrag · {0}", EntryItemViewModel.FormatSize(size)),
            _ => Loc.F("{0} Einträge · {1}", entries.Count, EntryItemViewModel.FormatSize(size)),
        };
    }

    [RelayCommand]
    private void Restore(TrashItemViewModel item)
    {
        var original = item.Entry.OriginalPath;
        if (File.Exists(original) || Directory.Exists(original))
        {
            _main.ShowDialog(new ConfirmViewModel(Loc.F("{0} gibt es dort schon", item.Name),
                Loc.F("Im Ordner {0} liegt schon etwas mit diesem Namen. ByteHop überschreibt es nicht, sondern holt das gelöschte unter einem freien Namen zurück, etwa „{1}“.", item.Location, FreeNameExample(item.Name, item.IsFolder)),
                Loc.T("Unter neuem Namen zurückholen"), () => RestoreAsync(item, keepBoth: true), _main, isDanger: false));
            return;
        }

        _ = RestoreAsync(item, keepBoth: false);
    }

    [RelayCommand]
    private void DeleteForever(TrashItemViewModel item) =>
        _main.ShowDialog(new ConfirmViewModel(Loc.F("{0} endgültig löschen?", item.Name),
            Loc.T("Das Element verschwindet sofort aus dem Papierkorb und lässt sich nicht mehr zurückholen."),
            Loc.T("Endgültig löschen"), () => Run(() =>
            {
                _device.Trash.Delete(item.Entry.Id);
                Message = Loc.F("{0} ist endgültig gelöscht.", item.Name);
            }), _main));

    [RelayCommand(CanExecute = nameof(HasItems))]
    private void Clear() =>
        _main.ShowDialog(new ConfirmViewModel(Loc.T("Papierkorb leeren?"),
            Items.Count == 1
                ? Loc.T("Der Eintrag wird endgültig gelöscht und lässt sich nicht mehr zurückholen.")
                : Loc.F("Alle {0} Einträge werden endgültig gelöscht und lassen sich nicht mehr zurückholen.", Items.Count),
            Loc.T("Papierkorb leeren"), () => Run(() =>
            {
                _device.Trash.Clear();
                Message = Loc.T("Der Papierkorb ist leer.");
            }), _main));

    [RelayCommand]
    private void Back() => _main.OpenSettings();

    private Task RestoreAsync(TrashItemViewModel item, bool keepBoth) => Run(() =>
    {
        var target = _device.Trash.Restore(item.Entry.Id, keepBoth);
        Message = Loc.F("{0} liegt wieder in {1}.", Path.GetFileName(target), Path.GetDirectoryName(target));
    });

    private Task Run(Action action)
    {
        try
        {
            action();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Message = Loc.F("Das hat nicht geklappt: {0}", e.Message);
            Refresh();
        }

        return Task.CompletedTask;
    }

    private static string FreeNameExample(string name, bool isFolder) => isFolder
        ? $"{name} (2)"
        : $"{Path.GetFileNameWithoutExtension(name)} (2){Path.GetExtension(name)}";
}
