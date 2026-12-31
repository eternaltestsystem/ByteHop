using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ByteHop.Core.Devices;
using ByteHop.Core.Files;
using ByteHop.Core.Sessions;
using ByteHop.Localization;

namespace ByteHop.ViewModels;

/// <summary>A share, a storage place or a folder entry in one side of the double view.</summary>
public sealed partial class EntryItemViewModel : ObservableObject
{
    private Func<EntryItemViewModel, Task<Bitmap?>>? _loadThumbnail;
    private Bitmap? _thumbnail;

    public EntryItemViewModel(string name, bool isFolder, long size = 0, DateTimeOffset? modified = null,
        string? shareId = null, FileRef? rootPath = null, string? rootDetail = null)
    {
        Name = name;
        IsFolder = isFolder;
        Size = size;
        Modified = modified ?? DateTimeOffset.MinValue;
        ShareId = shareId;
        RootPath = rootPath;
        IsRoot = shareId is not null || rootPath is not null;
        Detail = rootDetail ?? (isFolder
            ? IsRoot ? Loc.T("Freigabe") : Loc.T("Ordner")
            : modified is { } date && date > DateTimeOffset.MinValue
                ? $"{FormatSize(size)} · {Loc.Date(date.ToLocalTime())}"
                : FormatSize(size));
    }

    /// <summary>The name exactly as the device has it; used to ask for the file.</summary>
    public string Name { get; }

    /// <summary>The name as shown: invisible and direction-changing characters as "_" (<see cref="FileNames.ForDisplay"/>).</summary>
    public string DisplayName => FileNames.ForDisplay(Name);

    /// <summary>For screen readers, on the check box.</summary>
    public string SelectLabel => Loc.F("{0} auswählen", DisplayName);

    public bool IsFolder { get; }

    public long Size { get; }

    public DateTimeOffset Modified { get; }

    /// <summary>The row has room for a preview: 32 pixels instead of the small symbol.</summary>
    public bool ShowThumbnailSlot { get; private set; }

    /// <summary>
    /// The preview, loaded the first time the row asks for it. Rows are only created while visible,
    /// so only visible images are loaded.
    /// </summary>
    public Bitmap? Thumbnail
    {
        get
        {
            if (_loadThumbnail is { } load)
            {
                _loadThumbnail = null;
                _ = LoadThumbnailAsync(load);
            }

            return _thumbnail;
        }
    }

    public bool HasThumbnail => _thumbnail is not null;

    public bool ShowSymbol => !HasThumbnail;

    /// <summary>Set for the other device's shares.</summary>
    public string? ShareId { get; }

    /// <summary>Set for this device's shares and storage places.</summary>
    public FileRef? RootPath { get; }

    /// <summary>
    /// On this device, outside every share: only this device sees it. Shown in a different colour;
    /// uploading from it still works.
    /// </summary>
    public bool IsPrivate { get; init; }

    /// <summary>An entry of the first level; it cannot be selected for a transfer.</summary>
    public bool IsRoot { get; }

    public bool CanSelect => !IsRoot;

    [ObservableProperty] public partial bool IsSelected { get; set; }

    /// <summary>For example "Ordner" or "3,1 MB · 19.12.2026".</summary>
    public string Detail { get; }

    /// <summary>Makes room for a preview; <paramref name="load"/> is given for images only.</summary>
    public void PrepareThumbnail(Func<EntryItemViewModel, Task<Bitmap?>>? load)
    {
        ShowThumbnailSlot = true;
        _loadThumbnail = load;
    }

    private async Task LoadThumbnailAsync(Func<EntryItemViewModel, Task<Bitmap?>> load)
    {
        var bitmap = await load(this);
        if (bitmap is null)
        {
            return;
        }

        _thumbnail = bitmap;
        OnPropertyChanged(nameof(Thumbnail));
        OnPropertyChanged(nameof(HasThumbnail));
        OnPropertyChanged(nameof(ShowSymbol));
    }

    public static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => Loc.F("{0} Byte", bytes),
        < 1024 * 1024 => $"{Math.Max(1, bytes / 1024)} KB",
        < 1024L * 1024 * 1024 => (bytes / 1024d / 1024).ToString("0.0", Loc.Culture) + " MB",
        _ => (bytes / 1024d / 1024 / 1024).ToString("0.0", Loc.Culture) + " GB",
    };

    /// <summary>A transfer speed: MB/s, below one MB/s in KB/s.</summary>
    public static string FormatSpeed(double bytesPerSecond) => bytesPerSecond < 1024 * 1024
        ? $"{Math.Max(0, bytesPerSecond / 1024):0} KB/s"
        : (bytesPerSecond / 1024 / 1024).ToString("0.0", Loc.Culture) + " MB/s";
}

/// <summary>
/// One side of the double view: first the shares (and on this device the storage places), then the
/// folders below one of them.
/// </summary>
public abstract partial class PaneViewModel : ViewModelBase
{
    /// <summary>Edge length of a preview: 32 pixels shown, more than twice that for sharp screens.</summary>
    public const int ThumbnailEdge = 72;

    private const int MaxCachedThumbnails = 500;

    private readonly List<string> _segments = new();
    private readonly SemaphoreSlim _thumbnailSlots = new(4, 4);
    private readonly Dictionary<string, Bitmap> _thumbnails = new(StringComparer.Ordinal);
    private readonly Stack<double> _scrollAbove = new();
    private double? _nextScroll;
    private int _loadVersion;
    private bool _selectingAll;

    protected PaneViewModel(string title) => Title = title;

    /// <summary>The selection or the folder changed.</summary>
    public event EventHandler? StateChanged;

    /// <summary>
    /// A new list is shown and should stand at this offset: the top for a folder just opened, where it
    /// was for a folder gone back to, unchanged after reloading.
    /// </summary>
    public event EventHandler<double>? ScrollRequested;

    [ObservableProperty] public partial string Title { get; set; }

    public ObservableCollection<EntryItemViewModel> Entries { get; } = new();

    /// <summary>The opened first-level entry, or <c>null</c> while the first level is shown.</summary>
    protected EntryItemViewModel? Root { get; private set; }

    /// <summary>Path below <see cref="Root"/> with <c>/</c>.</summary>
    public string RelativePath => string.Join('/', _segments);

    /// <summary>Inside a share or folder, so files can be chosen or received.</summary>
    public bool IsInFolder => Root is not null;

    /// <summary>For example "Bilder › Urlaub 2026", or "Freigaben".</summary>
    [ObservableProperty] public partial string Location { get; set; } = Loc.T("Freigaben");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty))]
    public partial bool IsLoading { get; set; }

    /// <summary>Why nothing can be shown, such as the view mode hiding the other device's shares.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty))]
    public partial string? Message { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UpCommand))]
    public partial bool CanGoUp { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty))]
    public partial bool IsEmpty { get; set; }

    /// <summary>Shown in red while the delete mode applies to this side.</summary>
    [ObservableProperty] public partial bool IsDanger { get; set; }

    /// <summary>Whether the folder shown is shared; <c>null</c> where it does not matter.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLocationBadge), nameof(LocationBadge), nameof(LocationBadgeHint),
        nameof(IsLocationPrivate), nameof(IsLocationShared))]
    public partial bool? LocationShared { get; set; }

    public bool HasLocationBadge => LocationShared is not null;

    public bool IsLocationPrivate => LocationShared == false;

    public bool IsLocationShared => LocationShared == true;

    public string LocationBadge => LocationShared == true ? Loc.T("Freigegeben") : Loc.T("Nur für dich");

    public string LocationBadgeHint => LocationShared == true
        ? Loc.T("Das andere Gerät sieht diesen Ordner, wenn die Sichtweise es erlaubt.")
        : Loc.T("Nicht freigegeben: Nur du siehst diesen Ordner. Hochladen von hier geht trotzdem.");

    /// <summary>The bar at the bottom: what happens with the selection.</summary>
    [ObservableProperty] public partial string FooterHint { get; set; } = string.Empty;

    [ObservableProperty] public partial bool HasFooter { get; set; }

    public bool ShowEmpty => IsEmpty && !IsLoading && Message is null;

    public string EmptyText => Root is null ? EmptySharesText : Loc.T("Dieser Ordner ist leer.");

    public int SelectedCount => Entries.Count(e => e.IsSelected);

    public IReadOnlyList<string> SelectedNames => Entries.Where(e => e.IsSelected).Select(e => e.Name).ToList();

    /// <summary>The checkbox above the list: inside a folder with at least one entry.</summary>
    public bool ShowSelectAll => IsInFolder && Entries.Any(e => e.CanSelect);

    /// <summary>
    /// All entries of the folder selected, none, or <c>null</c> for some of them, which the checkbox
    /// shows with its own sign, however they were chosen.
    /// </summary>
    public bool? AllSelected
    {
        get
        {
            var selectable = Entries.Where(e => e.CanSelect).ToList();
            var selected = selectable.Count(e => e.IsSelected);
            return selected == 0 ? false : selected == selectable.Count ? true : null;
        }
    }

    /// <summary>How far the list is scrolled down; the view keeps it up to date.</summary>
    public double ScrollOffset { get; set; }

    protected abstract string EmptySharesText { get; }

    protected virtual string FirstLevelName => Loc.T("Freigaben");

    /// <summary>This side shows previews of images.</summary>
    protected virtual bool ThumbnailsActive => false;

    /// <summary>All selected: select none. Some or none: select all.</summary>
    [RelayCommand]
    private void ToggleAll()
    {
        var select = AllSelected != true;
        _selectingAll = true;
        try
        {
            foreach (var entry in Entries.Where(e => e.CanSelect))
            {
                entry.IsSelected = select;
            }
        }
        finally
        {
            _selectingAll = false;
        }

        OnStateChanged();
    }

    [RelayCommand]
    private async Task Open(EntryItemViewModel entry)
    {
        if (!entry.IsFolder)
        {
            entry.IsSelected = !entry.IsSelected; // tapping a file selects it
            return;
        }

        if (Root is null)
        {
            Root = entry;
        }
        else
        {
            _segments.Add(entry.Name);
        }

        _scrollAbove.Push(ScrollOffset);
        _nextScroll = 0;
        await ReloadAsync();
    }

    [RelayCommand(CanExecute = nameof(CanGoUp))]
    private async Task Up()
    {
        if (_segments.Count > 0)
        {
            _segments.RemoveAt(_segments.Count - 1);
        }
        else
        {
            Root = null;
        }

        _nextScroll = _scrollAbove.TryPop(out var offset) ? offset : 0;
        await ReloadAsync();
    }

    [RelayCommand]
    public async Task ReloadAsync()
    {
        var version = ++_loadVersion;
        var scroll = _nextScroll ?? ScrollOffset;
        _nextScroll = null;
        IsLoading = true;
        Message = null;
        CanGoUp = Root is not null;
        Location = Root is null ? FirstLevelName
            : FileNames.ForDisplay(string.Join(" › ", new[] { Root.Name }.Concat(_segments)));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(IsInFolder));
        try
        {
            var items = Root is null ? await LoadFirstLevelAsync() : await LoadFolderAsync(Root, RelativePath);
            if (version != _loadVersion)
            {
                return; // a newer load replaced this one
            }

            OfferThumbnails(items, version);
            SetEntries(items);
            ScrollRequested?.Invoke(this, scroll);
            LocationShared = Root is null ? null : IsCurrentFolderShared();
        }
        catch (RequestDeniedException denied) when (version == _loadVersion)
        {
            SetEntries([]);
            Message = DescribeDenial(denied.Reason);
        }
        catch (Exception e) when (version == _loadVersion && e is IOException or UnauthorizedAccessException)
        {
            SetEntries([]);
            Message = DescribeFailure(e);
        }
        finally
        {
            if (version == _loadVersion)
            {
                IsEmpty = Entries.Count == 0;
                IsLoading = false;
                OnStateChanged();
            }
        }
    }

    /// <summary>Back to the first level, for example after the session changed.</summary>
    public void ResetToFirstLevel()
    {
        Root = null;
        _segments.Clear();
        _scrollAbove.Clear();
        _nextScroll = 0;
        SetEntries([]);
    }

    /// <summary>For the badge in the header; <c>null</c> where sharing does not matter, as on the other device.</summary>
    protected virtual bool? IsCurrentFolderShared() => null;

    /// <summary>The preview of a file in the folder shown, as PNG, or <c>null</c>.</summary>
    protected virtual Task<byte[]?> FetchThumbnailAsync(EntryItemViewModel root, string relativePath) =>
        Task.FromResult<byte[]?>(null);

    /// <summary>Forgets the previews, for example when the session changes.</summary>
    protected void ClearThumbnails() => _thumbnails.Clear();

    private void OfferThumbnails(IReadOnlyList<EntryItemViewModel> items, int version)
    {
        if (!ThumbnailsActive || Root is not { } root)
        {
            return;
        }

        var folder = RelativePath;
        foreach (var item in items)
        {
            var isImage = !item.IsFolder && Device.CanHaveThumbnail(item.Name);
            item.PrepareThumbnail(isImage ? entry => LoadThumbnailAsync(entry, root, folder, version) : null);
        }
    }

    private async Task<Bitmap?> LoadThumbnailAsync(EntryItemViewModel entry, EntryItemViewModel root, string folder, int version)
    {
        var path = folder.Length == 0 ? entry.Name : $"{folder}/{entry.Name}";
        var key = $"{root.ShareId ?? root.RootPath?.Path}|{path}|{entry.Size}|{entry.Modified.UtcTicks}";
        if (_thumbnails.TryGetValue(key, out var cached))
        {
            return cached;
        }

        await _thumbnailSlots.WaitAsync();
        try
        {
            if (version != _loadVersion)
            {
                return null; // the folder changed meanwhile
            }

            var png = await FetchThumbnailAsync(root, path);
            // From the other device: a few bytes could claim a picture of billions of pixels, and decoding that
            // would take all memory here. Previews are small PNGs (at most 256 pixels a side), nothing else.
            if (png is null || !ImageHeader.IsSmallPng(png, 256))
            {
                return null;
            }

            var bitmap = await Task.Run(() => new Bitmap(new MemoryStream(png)));
            if (_thumbnails.Count >= MaxCachedThumbnails)
            {
                _thumbnails.Clear();
            }

            _thumbnails[key] = bitmap;
            return bitmap;
        }
        catch (Exception e) when (e is IOException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
        finally
        {
            _thumbnailSlots.Release();
        }
    }

    protected abstract Task<IReadOnlyList<EntryItemViewModel>> LoadFirstLevelAsync();

    protected abstract Task<IReadOnlyList<EntryItemViewModel>> LoadFolderAsync(EntryItemViewModel root, string path);

    protected virtual string DescribeDenial(DenialReason reason) => reason switch
    {
        DenialReason.OutsideShare => Loc.T("Dieser Ordner liegt außerhalb der Freigabe."),
        _ => Loc.T("Diesen Ordner gibt es nicht mehr, oder er lässt sich nicht lesen."),
    };

    protected virtual string DescribeFailure(Exception e) => Loc.T("Dieser Ordner lässt sich nicht lesen.");

    protected void OnStateChanged()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(AllSelected));
        OnPropertyChanged(nameof(ShowSelectAll));
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    protected static IReadOnlyList<EntryItemViewModel> ToItems(IEnumerable<FileEntry> entries) =>
        entries.Select(e => new EntryItemViewModel(e.Name, e.IsDirectory, e.Size, e.LastModified)).ToList();

    private void SetEntries(IReadOnlyList<EntryItemViewModel> items)
    {
        foreach (var old in Entries)
        {
            old.PropertyChanged -= OnEntryChanged;
        }

        Entries.Clear();
        foreach (var item in items)
        {
            item.PropertyChanged += OnEntryChanged;
            Entries.Add(item);
        }

        OnPropertyChanged(nameof(AllSelected));
        OnPropertyChanged(nameof(ShowSelectAll));
    }

    private void OnEntryChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(EntryItemViewModel.IsSelected) && !_selectingAll)
        {
            OnStateChanged();
        }
    }
}

/// <summary>Left side: this device's shares and storage places.</summary>
public sealed class LocalPaneViewModel : PaneViewModel
{
    private readonly Device _device;

    public LocalPaneViewModel(Device device) : base(Loc.F("Mein Gerät · {0}", device.Name)) => _device = device;

    /// <summary>The folder shown, or <c>null</c> on the first level.</summary>
    public FileRef? CurrentFolder => Root?.RootPath is { } root
        ? new FileRef(Path.Combine([root.Path, .. RelativePath.Split('/', StringSplitOptions.RemoveEmptyEntries)]))
        : null;

    /// <summary>Files may be put here: inside a folder, and not a system folder.</summary>
    public bool CanReceive => CurrentFolder is { } folder && !_device.IsReadOnlyFolder(folder);

    protected override string FirstLevelName => Loc.T("Freigaben und Speicher");

    protected override bool ThumbnailsActive => _device.ShowsThumbnails;

    protected override string EmptySharesText =>
        Loc.T("Du hast noch keinen Ordner freigegeben. Das geht auf der Seite „Freigaben“.");

    protected override Task<byte[]?> FetchThumbnailAsync(EntryItemViewModel root, string relativePath) =>
        root.RootPath is { } rootPath
            ? _device.MakeThumbnailAsync(new FileRef(Path.Combine([rootPath.Path, .. relativePath.Split('/')])), ThumbnailEdge)
            : Task.FromResult<byte[]?>(null);

    protected override Task<IReadOnlyList<EntryItemViewModel>> LoadFirstLevelAsync()
    {
        var shareRoots = SharedRoots();
        var shares = _device.GetShares()
            .Select(s => new EntryItemViewModel(s.Name, true, rootPath: s.Root, rootDetail: Loc.T("Freigabe")));
        var places = _device.HasStorageAccess || !_device.UsesOwnFolderBrowser
            ? _device.StorageRoots.Select(r =>
            {
                var shared = IsShared(_device.NormalizePath(r.Root), shareRoots);
                return new EntryItemViewModel(PlaceName(r), true, rootPath: r.Root,
                    rootDetail: shared ? Loc.F("Freigabe · {0}", r.Root.Path) : Loc.F("Nur für dich · {0}", r.Root.Path))
                {
                    IsPrivate = !shared,
                };
            })
            : [];
        return Task.FromResult<IReadOnlyList<EntryItemViewModel>>(shares.Concat(places).ToList());
    }

    protected override async Task<IReadOnlyList<EntryItemViewModel>> LoadFolderAsync(EntryItemViewModel root, string path)
    {
        var folder = CurrentFolder ?? throw new RequestDeniedException(DenialReason.NotFound);
        if (!Directory.Exists(folder.Path))
        {
            throw new RequestDeniedException(DenialReason.NotFound);
        }

        var entries = await Task.Run(() => _device.ListAsync(folder));
        var shareRoots = SharedRoots();
        var normalized = _device.NormalizePath(folder).Path;
        return entries.Select(e => new EntryItemViewModel(e.Name, e.IsDirectory, e.Size, e.LastModified)
        {
            IsPrivate = !IsShared(new FileRef(Path.Combine(normalized, e.Name)), shareRoots),
        }).ToList();
    }

    protected override bool? IsCurrentFolderShared() =>
        CurrentFolder is { } folder ? IsShared(_device.NormalizePath(folder), SharedRoots()) : null;

    private IReadOnlyList<FileRef> SharedRoots() => _device.GetShares().Select(s => s.Root).ToList();

    /// <summary>Inside one of the shares, so the other device can see it.</summary>
    private bool IsShared(FileRef path, IReadOnlyList<FileRef> shareRoots) =>
        shareRoots.Any(root => _device.IsSameOrUnder(path, root));

    public static string PlaceName(StorageRoot root) => root.Kind switch
    {
        StorageRootKind.Internal => Loc.T("Interner Speicher"),
        StorageRootKind.Removable => Loc.T("SD-Karte"),
        _ => Loc.T("Benutzerordner"),
    };
}

/// <summary>Right side: the other device's shares, fetched through the session.</summary>
public sealed class RemotePaneViewModel : PaneViewModel
{
    private readonly Device _device;
    private Session? _session;
    private string _peerName = string.Empty;

    public RemotePaneViewModel(Device device) : base(Loc.T("Gegenüber")) => _device = device;

    protected override bool ThumbnailsActive => _device.ShowsThumbnails;

    /// <summary>Id of the open share, or <c>null</c> on the first level.</summary>
    public string? ShareId => Root?.ShareId;

    /// <summary>The open folder is a system folder there: only fetching, no uploading or deleting.</summary>
    public bool IsReadOnly { get; private set; }

    protected override string EmptySharesText => Loc.F("{0} hat noch keinen Ordner freigegeben.", _peerName);

    protected override Task<byte[]?> FetchThumbnailAsync(EntryItemViewModel root, string relativePath) =>
        _session is { } session && root.ShareId is { } shareId
            ? session.GetThumbnailAsync(shareId, relativePath, ThumbnailEdge)
            : Task.FromResult<byte[]?>(null);

    public void Attach(Session session, string peerName)
    {
        _session = session;
        _peerName = peerName;
        Title = peerName;
        ClearThumbnails();
        ResetToFirstLevel();
    }

    /// <summary>
    /// The other device added or removed a share. On the first level the list is loaded again; inside a
    /// share that is no longer offered, the view goes back to the first level. Returns the name of that
    /// share, or null when the open folder is still shared.
    /// </summary>
    public async Task<string?> RefreshSharesAsync()
    {
        if (_session is not { CanSeeOtherShares: true } session)
        {
            return null;
        }

        if (Root is not { } root)
        {
            await ReloadAsync();
            return null;
        }

        IReadOnlyList<RemoteShare> shares;
        try
        {
            shares = await session.GetSharesAsync();
        }
        catch (Exception e) when (e is IOException or RequestDeniedException)
        {
            return null;
        }

        if (shares.Any(share => share.Id == root.ShareId))
        {
            return null;
        }

        ResetToFirstLevel();
        await ReloadAsync();
        return root.Name;
    }

    protected override async Task<IReadOnlyList<EntryItemViewModel>> LoadFirstLevelAsync()
    {
        var session = _session ?? throw new IOException("Not connected.");
        IsReadOnly = false;
        if (!session.CanSeeOtherShares)
        {
            throw new RequestDeniedException(DenialReason.SharesHidden);
        }

        return (await session.GetSharesAsync())
            .Select(s => new EntryItemViewModel(s.Name, true, shareId: s.Id)).ToList();
    }

    protected override async Task<IReadOnlyList<EntryItemViewModel>> LoadFolderAsync(EntryItemViewModel root, string path)
    {
        var session = _session ?? throw new IOException("Not connected.");
        var folder = await session.ListFolderAsync(root.ShareId!, path);
        IsReadOnly = folder.IsReadOnly;
        return ToItems(folder.Entries);
    }

    protected override string DescribeDenial(DenialReason reason) => reason switch
    {
        DenialReason.SharesHidden => Loc.T("Keine Berechtigung, die Dateien deines Gegenübers zu sehen."),
        _ => base.DescribeDenial(reason),
    };

    protected override string DescribeFailure(Exception e) => Loc.F("{0} antwortet nicht.", _peerName);
}

/// <summary>
/// The double view: this device on the left, the other one on the right, with fetching, uploading,
/// deleting and the delete mode of the other device.
/// </summary>
public sealed partial class FilesViewModel : ViewModelBase
{
    private readonly Device _device;
    private readonly MainViewModel _main;
    private readonly DispatcherTimer _deleteTimer;
    private Session? _session;
    private string _peerName = string.Empty;
    private CancellationTokenSource? _transfer;
    private TransferSpeed _speed = new();
    private long _transferStarted;
    private DateTimeOffset _otherDeleteModeEnds;

    public FilesViewModel(Device device, MainViewModel main)
    {
        _device = device;
        _main = main;
        device.Journal.Changed += (_, _) => Dispatcher.UIThread.Post(RefreshPending);
        device.ServedTransferChanged += (_, report) => Dispatcher.UIThread.Post(() => OnServedTransferChanged(report));
        Local = new LocalPaneViewModel(device);
        Remote = new RemotePaneViewModel(device);
        Local.StateChanged += (_, _) => UpdateState();
        Remote.StateChanged += (_, _) => UpdateState();
        _deleteTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _deleteTimer.Tick += (_, _) => UpdateDeleteMode();
    }

    public LocalPaneViewModel Local { get; }

    public RemotePaneViewModel Remote { get; }

    /// <summary>On phones only one side shows; true for "Gegenüber".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLocalOnly), nameof(ShowLocalPane), nameof(ShowRemotePane))]
    public partial bool ShowRemote { get; set; } = true;

    /// <summary>Set by the view on narrow screens: two tabs instead of two columns.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLocalPane), nameof(ShowRemotePane))]
    public partial bool IsCompact { get; set; }

    public bool ShowLocalOnly
    {
        get => !ShowRemote;
        set => ShowRemote = !value;
    }

    public bool ShowLocalPane => !IsCompact || !ShowRemote;

    public bool ShowRemotePane => !IsCompact || ShowRemote;

    // ---- Transfer ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowStatus), nameof(ShowPending))]
    [NotifyCanExecuteChangedFor(nameof(PullCommand), nameof(PushCommand), nameof(DeleteCommand), nameof(CancelTransferCommand),
        nameof(ResumeCommand))]
    public partial bool IsTransferring { get; set; }

    /// <summary>Transfers with the connected device that broke off before; they can be continued.</summary>
    public ObservableCollection<PendingTransferItemViewModel> Pending { get; } = [];

    public bool ShowPending => Pending.Count > 0 && !IsTransferring;

    /// <summary>File name, or what the transfer waits for.</summary>
    [ObservableProperty] public partial string TransferTitle { get; set; } = string.Empty;

    /// <summary>For example "62 % · 1,9 von 3,1 MB · Datei 1 von 2".</summary>
    [ObservableProperty] public partial string TransferDetail { get; set; } = string.Empty;

    [ObservableProperty] public partial double TransferPercent { get; set; }

    [ObservableProperty] public partial bool TransferIndeterminate { get; set; }

    /// <summary>The outcome of the last action, until dismissed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowStatus))]
    public partial string? Status { get; set; }

    public bool ShowStatus => !IsTransferring && Status is not null;

    // ---- Delete mode of the other device ----

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteCommand), nameof(StartDeleteModeCommand), nameof(EndDeleteModeCommand))]
    public partial bool IsOtherDeleteMode { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartDeleteModeCommand))]
    public partial bool IsWaitingForDeleteMode { get; set; }

    /// <summary>"Löschmodus für RedOwlLake – noch 4:32".</summary>
    [ObservableProperty] public partial string OtherDeleteText { get; set; } = string.Empty;

    public string OtherDeleteNote => Loc.F("Gelöschtes landet 30 Tage im Papierkorb von {0}.", _peerName);

    /// <summary>The other device allows deleting and its shares are visible here.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartDeleteModeCommand))]
    public partial bool CanUseDeleteMode { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PushCommand))]
    public partial bool OtherAllowsPush { get; set; }

    public string PushLabel => Local.SelectedCount switch
    {
        0 => Loc.T("Hochladen →"),
        1 => Loc.T("1 hochladen →"),
        var n => Loc.F("{0} hochladen →", n),
    };

    public string PullLabel => Remote.SelectedCount == 0 ? Loc.T("← Herunterladen") : Loc.F("← {0} herunterladen", Remote.SelectedCount);

    public string DeleteLabel => Remote.SelectedCount == 0 ? Loc.T("Löschen") : Loc.F("{0} löschen", Remote.SelectedCount);

    private bool CanPull => !IsTransferring && _session is not null && Remote.SelectedCount > 0 && Local.CanReceive;

    private bool CanPush => !IsTransferring && _session is not null && OtherAllowsPush && Local.SelectedCount > 0
                            && Local.IsInFolder && Remote.IsInFolder && !Remote.IsReadOnly;

    private bool CanDelete => !IsTransferring && IsOtherDeleteMode && Remote.SelectedCount > 0 && !Remote.IsReadOnly;

    private bool CanStartDeleteMode => CanUseDeleteMode && !IsOtherDeleteMode && !IsWaitingForDeleteMode;

    public async Task AttachAsync(Session session, string peerName, string deviceName)
    {
        _session = session;
        _peerName = peerName;
        session.OtherDeleteModeChanged += (_, remaining) => Dispatcher.UIThread.Post(() =>
        {
            if (remaining <= TimeSpan.Zero)
            {
                SetOtherDeleteMode(TimeSpan.Zero);
            }
        });
        session.OtherSharesChanged += (_, _) => Dispatcher.UIThread.Post(async () =>
        {
            if (!ReferenceEquals(_session, session))
            {
                return;
            }

            if (await Remote.RefreshSharesAsync() is { } removed)
            {
                Status = Loc.F("„{0}“ ist bei {1} nicht mehr freigegeben.", removed, _peerName);
            }

            UpdateState();
        });
        // "Hochladen erlauben" or "Löschen erlauben" switched over there: buttons and hints follow at once.
        session.OtherPermissionsChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(_session, session))
            {
                UpdateState();
            }
        });
        Local.Title = Loc.F("Mein Gerät · {0}", deviceName);
        Remote.Attach(session, peerName);
        Local.ResetToFirstLevel();
        SetOtherDeleteMode(TimeSpan.Zero);
        Status = null;
        OnPropertyChanged(nameof(OtherDeleteNote));
        RefreshPending();
        await Task.WhenAll(Local.ReloadAsync(), Remote.ReloadAsync());
        UpdateState();
    }

    /// <summary>After a change of language: puts together again the texts that were put together before.</summary>
    public Task RefreshTextsAsync()
    {
        Local.Title = Loc.F("Mein Gerät · {0}", _device.Name);
        RefreshPending();
        UpdateState();
        return _session is null ? Local.ReloadAsync() : Task.WhenAll(Local.ReloadAsync(), Remote.ReloadAsync());
    }

    /// <summary>Reads the broken-off transfers with the connected device again.</summary>
    private void RefreshPending()
    {
        Pending.Clear();
        if (_session is { } session && !IsTransferring)
        {
            foreach (var pending in _device.PendingTransfersWith(session.Peer))
            {
                Pending.Add(new PendingTransferItemViewModel(pending, _peerName));
            }
        }

        OnPropertyChanged(nameof(ShowPending));
        ResumeCommand.NotifyCanExecuteChanged();
    }

    private bool CanResume(PendingTransferItemViewModel? item) =>
        item is not null && !IsTransferring && _session is not null
        && (item.Pending.Direction == TransferDirection.Pull || OtherAllowsPush);

    /// <summary>Continues a broken-off transfer; files done before are not sent again.</summary>
    [RelayCommand(CanExecute = nameof(CanResume))]
    private Task Resume(PendingTransferItemViewModel item)
    {
        var session = _session!;
        var pending = item.Pending;
        var isPull = pending.Direction == TransferDirection.Pull;
        return RunTransferAsync(isPull ? Loc.T("heruntergeladen") : Loc.T("hochgeladen"), session.OtherPermissions?.ConfirmEach != false,
            (resolve, progress, token) => _device.ResumeAsync(session, pending, resolve, progress, token),
            isPull, isPull ? Path.GetFileName(pending.LocalFolder) : _peerName);
    }

    /// <summary>Forgets a broken-off transfer after asking; files done before stay.</summary>
    [RelayCommand]
    private void DiscardPending(PendingTransferItemViewModel item) =>
        _main.ShowDialog(new ConfirmViewModel(Loc.T("Abgebrochene Übertragung verwerfen?"),
            item.Pending.Direction == TransferDirection.Pull
                ? Loc.T("Fertig heruntergeladene Dateien bleiben. Die halb heruntergeladene Datei wird gelöscht, und die übrigen lassen sich nicht mehr fortsetzen.")
                : Loc.F("Fertig hochgeladene Dateien bleiben. Die übrigen lassen sich nicht mehr fortsetzen; was davon schon bei {0} liegt, löscht {1} nach 7 Tagen.", _peerName, _peerName),
            Loc.T("Verwerfen"), () =>
            {
                _device.DiscardPendingTransfer(item.Pending);
                return Task.CompletedTask;
            }, _main));

    public void Detach()
    {
        _transfer?.Cancel();
        _session = null;
        RefreshPending();
        SetOtherDeleteMode(TimeSpan.Zero);
        IsWaitingForDeleteMode = false;
    }

    [RelayCommand(CanExecute = nameof(CanPull))]
    private Task Pull()
    {
        var session = _session!;
        var shareId = Remote.ShareId!;
        var remoteFolder = Remote.RelativePath;
        var names = Remote.SelectedNames;
        var target = Local.CurrentFolder!;
        return RunTransferAsync(Loc.T("heruntergeladen"), session.OtherPermissions?.ConfirmEach != false,
            (resolve, progress, token) => _device.PullAsync(session, shareId, remoteFolder, names, target, resolve,
                progress, token),
            isPull: true);
    }

    [RelayCommand(CanExecute = nameof(CanPush))]
    private Task Push()
    {
        var session = _session!;
        var shareId = Remote.ShareId!;
        var remoteFolder = Remote.RelativePath;
        var names = Local.SelectedNames;
        var source = Local.CurrentFolder!;
        return RunTransferAsync(Loc.T("hochgeladen"), session.OtherPermissions?.ConfirmEach != false,
            (resolve, progress, token) => _device.PushAsync(session, source, names, shareId, remoteFolder, resolve,
                progress, token),
            isPull: false);
    }

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private async Task Delete()
    {
        var session = _session!;
        var names = Remote.SelectedNames;
        IsTransferring = true;
        TransferIndeterminate = true;
        TransferTitle = session.OtherPermissions?.ConfirmEach != false
            ? Loc.F("Warte auf Bestätigung von {0} …", _peerName)
            : Loc.T("Wird gelöscht …");
        TransferDetail = string.Empty;
        try
        {
            var failed = await _device.DeleteRemoteAsync(session, Remote.ShareId!, Remote.RelativePath, names);
            var deleted = names.Count - failed.Count;
            Status = failed.Count == 0
                ? Loc.F("{0} gelöscht. Sie liegen 30 Tage im Papierkorb von {1}.", Count(deleted), _peerName)
                : Loc.F("{0} gelöscht, {1} nicht: {2}.", Count(deleted), Count(failed.Count), string.Join(", ", failed));
        }
        catch (RequestDeniedException denied)
        {
            Status = Describe(denied.Reason);
        }
        catch (IOException)
        {
            Status = Loc.F("{0} antwortet nicht.", _peerName);
        }
        finally
        {
            IsTransferring = false;
            TransferIndeterminate = false;
            await Remote.ReloadAsync();
        }
    }

    [RelayCommand(CanExecute = nameof(CanStartDeleteMode))]
    private async Task StartDeleteMode()
    {
        if (_session is not { } session)
        {
            return;
        }

        IsWaitingForDeleteMode = true;
        Status = Loc.F("Warte auf die Zustimmung von {0} zum Löschmodus …", _peerName);
        try
        {
            var duration = await _device.RequestRemoteDeleteModeAsync(session);
            Status = null;
            SetOtherDeleteMode(duration);
        }
        catch (RequestDeniedException denied)
        {
            Status = denied.Reason == DenialReason.RejectedByUser
                ? Loc.F("{0} hat den Löschmodus abgelehnt.", _peerName)
                : Describe(denied.Reason);
        }
        catch (IOException)
        {
            Status = Loc.F("{0} antwortet nicht.", _peerName);
        }
        finally
        {
            IsWaitingForDeleteMode = false;
        }
    }

    [RelayCommand(CanExecute = nameof(IsOtherDeleteMode))]
    private async Task EndDeleteMode()
    {
        SetOtherDeleteMode(TimeSpan.Zero);
        if (_session is { } session)
        {
            try
            {
                await _device.EndRemoteDeleteModeAsync(session);
            }
            catch (Exception e) when (e is IOException or RequestDeniedException)
            {
                // It runs out on the other device anyway.
            }
        }
    }

    [RelayCommand(CanExecute = nameof(IsTransferring))]
    private void CancelTransfer() => _transfer?.Cancel();

    [RelayCommand]
    private void DismissStatus() => Status = null;

    /// <param name="folderLabel">Where conflicting names are, if not the folders open now (continuing a transfer).</param>
    private async Task RunTransferAsync(string verb, bool otherConfirms,
        Func<ConflictResolver, IProgress<TransferProgress>, CancellationToken, Task<TransferSummary>> run, bool isPull,
        string? folderLabel = null)
    {
        _transfer = new CancellationTokenSource();
        _speed = new TransferSpeed();
        _transferStarted = Stopwatch.GetTimestamp();
        IsTransferring = true;
        Status = null;
        TransferIndeterminate = true;
        TransferTitle = otherConfirms ? Loc.F("Warte auf Bestätigung von {0} …", _peerName) : Loc.T("Wird vorbereitet …");
        TransferDetail = string.Empty;
        TransferPercent = 0;
        var progress = new Progress<TransferProgress>(ShowProgress);
        ConflictResolver resolve = conflict => Dispatcher.UIThread.InvokeAsync(() => AskConflictAsync(conflict, isPull, folderLabel));
        var token = _transfer.Token;
        try
        {
            var summary = await Task.Run(() => run(resolve, progress, token), token);
            Status = summary.Skipped == 0
                ? $"{Count(summary.Transferred)} {verb}."
                : Loc.F("{0} {1}, {2} übersprungen.", Count(summary.Transferred), verb, Count(summary.Skipped));
        }
        catch (OperationCanceledException)
        {
            Status = Loc.T("Übertragung abgebrochen.");
        }
        catch (RequestDeniedException denied)
        {
            Status = Describe(denied.Reason);
        }
        catch (IOException)
        {
            Status = _session?.IsActive == true
                ? Loc.T("Die Übertragung ist unterbrochen. Du kannst sie oben fortsetzen.")
                : Loc.F("Die Verbindung zu {0} ist abgebrochen. Nach dem nächsten Verbinden kannst du die Übertragung fortsetzen.", _peerName);
        }
        catch (UnauthorizedAccessException)
        {
            Status = Loc.T("Auf diesem Gerät fehlt der Zugriff auf den Zielordner.");
        }
        finally
        {
            IsTransferring = false;
            TransferIndeterminate = false;
            _transfer.Dispose();
            _transfer = null;
            RefreshPending();
            await Task.WhenAll(Local.ReloadAsync(), Remote.ReloadAsync());
        }
    }

    private async Task<ConflictDecision?> AskConflictAsync(ConflictInfo conflict, bool isPull, string? folderLabel)
    {
        var folder = folderLabel ?? (isPull ? Local.Location : $"{_peerName} › {Remote.Location}");
        if (!string.IsNullOrEmpty(conflict.Folder))
        {
            folder += " › " + conflict.Folder.Replace("/", " › ");
        }

        TransferTitle = Loc.T("Wartet auf deine Wahl …");
        TransferIndeterminate = true;
        var dialog = new ConflictViewModel(conflict, folder, isPull ? Loc.T("auf diesem Gerät") : Loc.F("auf {0}", _peerName),
            isPull ? Loc.F("Von {0}", _peerName) : Loc.T("Von diesem Gerät"), _session?.OtherPermissions?.ConfirmEach != false && !isPull,
            _main);
        _main.ShowDialog(dialog);
        return await dialog.Result;
    }

    private void ShowProgress(TransferProgress p)
    {
        TransferIndeterminate = false;
        TransferTitle = p.FileName;
        TransferPercent = p.FileSize == 0 ? 100 : 100d * p.FileDone / p.FileSize;
        // The speed comes right after the percentage, so the phone's shortened line still shows it.
        var speed = _speed.Add(Stopwatch.GetElapsedTime(_transferStarted), p.Moved) is { } perSecond
            ? EntryItemViewModel.FormatSpeed(perSecond) + " · "
            : string.Empty;
        TransferDetail = $"{(int)TransferPercent} % · {speed}" + Loc.F("{0} von ", EntryItemViewModel.FormatSize(p.FileDone)) +
                         Loc.F("{0} · Datei {1} von {2}", EntryItemViewModel.FormatSize(p.FileSize), p.FileNumber, p.FileCount);
    }

    private void UpdateState()
    {
        var permissions = _session?.OtherPermissions;
        OtherAllowsPush = permissions?.AllowPush == true;
        CanUseDeleteMode = _session is { CanSeeOtherShares: true } && permissions?.AllowDelete == true;

        Local.HasFooter = _session is not null;
        Local.FooterHint = !OtherAllowsPush ? Loc.F("Hochladen ist bei {0} ausgeschaltet.", _peerName)
            : !Remote.IsInFolder ? Loc.T("Öffne rechts einen Ordner als Ziel.")
            : Remote.IsReadOnly ? Loc.T("Rechts ist ein Systemordner: dort kann nichts abgelegt werden.")
            : Loc.F("nach {0} › {1}", _peerName, Remote.Location);
        Remote.HasFooter = _session is { CanSeeOtherShares: true };
        Remote.FooterHint = IsOtherDeleteMode
            ? Remote.IsReadOnly && Remote.IsInFolder ? Loc.T("Systemordner: hier kann nichts gelöscht werden.") : string.Empty
            : !Local.IsInFolder ? Loc.T("Öffne links einen Ordner als Ziel.")
            : !Local.CanReceive ? Loc.T("Links ist ein Systemordner: dort kann nichts abgelegt werden.")
            : Loc.F("nach {0}", Local.Location);
        OnPropertyChanged(nameof(PushLabel));
        OnPropertyChanged(nameof(PullLabel));
        OnPropertyChanged(nameof(DeleteLabel));
        PullCommand.NotifyCanExecuteChanged();
        PushCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
    }

    private void SetOtherDeleteMode(TimeSpan duration)
    {
        _otherDeleteModeEnds = DateTimeOffset.UtcNow + duration;
        IsOtherDeleteMode = duration > TimeSpan.Zero;
        Remote.IsDanger = IsOtherDeleteMode;
        if (IsOtherDeleteMode)
        {
            _deleteTimer.Start();
        }
        else
        {
            _deleteTimer.Stop();
        }

        UpdateDeleteMode();
        UpdateState();
    }

    private void UpdateDeleteMode()
    {
        var left = _otherDeleteModeEnds - DateTimeOffset.UtcNow;
        if (IsOtherDeleteMode && left <= TimeSpan.Zero)
        {
            SetOtherDeleteMode(TimeSpan.Zero);
            return;
        }

        OtherDeleteText = Loc.F("Löschmodus für {0} – noch {1}", _peerName, FormatRemaining(left));
    }

    public static string FormatRemaining(TimeSpan left)
    {
        if (left < TimeSpan.Zero)
        {
            left = TimeSpan.Zero;
        }

        return $"{(int)left.TotalMinutes}:{left.Seconds:00}";
    }

    private static string Count(int files) => files == 1 ? Loc.T("1 Datei") : Loc.F("{0} Dateien", files);

    private string Describe(DenialReason reason) => reason switch
    {
        DenialReason.RejectedByUser => Loc.F("{0} hat abgelehnt.", _peerName),
        DenialReason.PushNotAllowed => Loc.F("Hochladen ist bei {0} ausgeschaltet.", _peerName),
        DenialReason.DeleteNotAllowed => Loc.F("Löschen ist bei {0} ausgeschaltet.", _peerName),
        DenialReason.DeleteModeInactive => Loc.T("Der Löschmodus ist abgelaufen. Schalte ihn erneut ein."),
        DenialReason.ProtectedPath => Loc.T("Das Ziel ist geschützt (Systemordner oder versteckt): dort kann nichts abgelegt oder gelöscht werden."),
        DenialReason.ShareRoot => Loc.T("Eine ganze Freigabe lässt sich nicht löschen."),
        DenialReason.OutsideShare => Loc.T("Das liegt außerhalb der Freigabe."),
        DenialReason.SharesHidden => Loc.F("Bei dieser Sichtweise siehst du die Ordner von {0} nicht.", _peerName),
        DenialReason.Corrupted => Loc.T("Eine Datei ist nicht unverändert angekommen und wurde verworfen. Übertrage sie bitte noch einmal."),
        DenialReason.ChangedDuringTransfer => Loc.T("Eine Datei wurde während der Übertragung verändert und deshalb verworfen. Übertrage sie bitte noch einmal."),
        DenialReason.CancelledByOther => Loc.F("{0} hat die Übertragung abgebrochen.", _peerName),
        _ => Loc.T("Das ging nicht: Die Datei oder der Ordner fehlt oder lässt sich nicht lesen."),
    };
}

/// <summary>A transfer with the connected device that broke off, shown above the two sides.</summary>
public sealed class PendingTransferItemViewModel(PendingTransfer pending, string peerName)
{
    public PendingTransfer Pending { get; } = pending;

    /// <summary>"Herunterladen von RedOwl unterbrochen".</summary>
    public string Title { get; } = pending.Direction == TransferDirection.Pull
        ? Loc.F("Herunterladen von {0} unterbrochen", peerName)
        : Loc.F("Hochladen zu {0} unterbrochen", peerName);

    /// <summary>"3 von 10 Dateien fehlen noch · Ziel: Downloads · Heute, 14:02".</summary>
    public string Detail { get; } = string.Join(" · ",
        pending.Remaining.Count == 1 ? Loc.F("1 von {0} Dateien fehlt noch", pending.TotalFiles) : Loc.F("{0} von {1} Dateien fehlen noch", pending.Remaining.Count, pending.TotalFiles),
        pending.Direction == TransferDirection.Pull
            ? Loc.F("Ziel: {0}", System.IO.Path.GetFileName(pending.LocalFolder))
            : Loc.F("aus {0}", System.IO.Path.GetFileName(pending.LocalFolder)),
        $"{LogTexts.Day(pending.Updated.ToLocalTime())}, {pending.Updated.ToLocalTime():HH:mm}");
}
