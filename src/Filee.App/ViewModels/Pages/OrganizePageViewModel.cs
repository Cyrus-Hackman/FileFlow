// Organize & Deduplicate workspace:
// - Select one or more folders
// - Scan for SHA-256 verified duplicates (never auto-deleted, explicit selection + confirmation before Trash)
// - Folder storage usage breakdown + extension/size/date filtering + safe user-initiated file actions.

using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Filee.Core.History;
using Filee.Core.Localization;
using Filee.Core.Organizing;
using Filee.Core.Platform;

namespace Filee.App.ViewModels.Pages;

public sealed partial class DuplicateCopyViewModel : ObservableObject
{
    private readonly Action _onSelectionChanged;

    public DuplicateCopyViewModel(DuplicateFileItem item, bool isOldestReference, ILocalizer loc, Action onSelectionChanged)
    {
        Item = item;
        _onSelectionChanged = onSelectionChanged;
        FileName = item.FileName;
        FullPath = item.FullPath;
        DirectoryPath = item.DirectoryPath;
        SizeText = DashboardStats.FormatBytes(item.SizeBytes);
        ModifiedText = item.ModifiedUtc.ToLocalTime().ToString("g");
        RoleBadge = isOldestReference ? loc["organize.original_oldest"] : loc["organize.duplicate_copy"];
        IsOldestReference = isOldestReference;
    }

    public DuplicateFileItem Item { get; }
    public string FileName { get; }
    public string FullPath { get; }
    public string DirectoryPath { get; }
    public string SizeText { get; }
    public string ModifiedText { get; }
    public string RoleBadge { get; }
    public bool IsOldestReference { get; }

    [ObservableProperty] private bool _isSelected;

    partial void OnIsSelectedChanged(bool value) => _onSelectionChanged();
}

public sealed partial class DuplicateGroupViewModel : ObservableObject
{
    private readonly ILocalizer _loc;

    public DuplicateGroupViewModel(DuplicateGroup group, ILocalizer loc, Action onSelectionChanged)
    {
        Group = group;
        _loc = loc;
        HeaderTitle = group.Files[0].FileName;
        FileSizeText = DashboardStats.FormatBytes(group.FileSizeBytes);
        WastedText = loc.Format("organize.wasted_space", DashboardStats.FormatBytes(group.WastedBytes));
        CopyCountText = loc.Format("organize.copies_count", group.Files.Count);
        ShortHash = group.Sha256Hex.Length > 12 ? group.Sha256Hex[..12] + "…" : group.Sha256Hex;
        FullHash = group.Sha256Hex;

        for (var i = 0; i < group.Files.Count; i++)
            Copies.Add(new DuplicateCopyViewModel(group.Files[i], i == 0, loc, () =>
            {
                OnPropertyChanged(nameof(AllCopiesSelectedWarning));
                onSelectionChanged();
            }));
    }

    public DuplicateGroup Group { get; }
    public string HeaderTitle { get; }
    public string FileSizeText { get; }
    public string WastedText { get; }
    public string CopyCountText { get; }
    public string ShortHash { get; }
    public string FullHash { get; }
    public ObservableCollection<DuplicateCopyViewModel> Copies { get; } = [];

    public bool AllCopiesSelectedWarning => Copies.Count > 0 && Copies.All(c => c.IsSelected);

    [RelayCommand]
    private void SelectDuplicatesKeepOldest()
    {
        for (var i = 0; i < Copies.Count; i++)
            Copies[i].IsSelected = i > 0;
    }

    [RelayCommand]
    private void ClearSelection()
    {
        foreach (var copy in Copies)
            copy.IsSelected = false;
    }
}

public sealed partial class ScannedFileViewModel : ObservableObject
{
    private readonly IPlatformServices _platform;
    private readonly Action _onSelectionChanged;

    public ScannedFileViewModel(ScannedFileInfo info, IPlatformServices platform, Action onSelectionChanged)
    {
        Info = info;
        _platform = platform;
        _onSelectionChanged = onSelectionChanged;
        Name = info.Name;
        DirectoryPath = info.DirectoryPath;
        FullPath = info.FullPath;
        ExtensionBadge = string.IsNullOrWhiteSpace(info.Extension) ? "FILE" : info.Extension.ToUpperInvariant();
        SizeText = DashboardStats.FormatBytes(info.SizeBytes);
        ModifiedText = info.ModifiedUtc.ToLocalTime().ToString("g");
    }

    public ScannedFileInfo Info { get; }
    public string Name { get; }
    public string DirectoryPath { get; }
    public string FullPath { get; }
    public string ExtensionBadge { get; }
    public string SizeText { get; }
    public string ModifiedText { get; }

    [ObservableProperty] private bool _isSelected;

    partial void OnIsSelectedChanged(bool value) => _onSelectionChanged();

    [RelayCommand]
    private void OpenFile()
    {
        if (File.Exists(FullPath))
            _platform.OpenFile(FullPath);
    }

    [RelayCommand]
    private void OpenFolder()
    {
        if (File.Exists(FullPath))
            _platform.RevealInFileManager(FullPath);
    }
}

public sealed class TypeBreakdownItem(FileTypeBreakdown stat, long totalBytes)
{
    public string Label { get; } = stat.Label;
    public int FileCount { get; } = stat.FileCount;
    public string SizeText { get; } = DashboardStats.FormatBytes(stat.TotalBytes);
    public string ShareText { get; } = $"{stat.SharePercent:0.#}%";
    public double ShareValue { get; } = totalBytes > 0 ? Math.Clamp(stat.TotalBytes * 100.0 / totalBytes, 0, 100) : 0;
}

public sealed partial class OrganizePageViewModel : ObservableObject, IDisposable, ISearchablePage
{
    private readonly ILocalizer _loc;
    private readonly IPlatformServices _platform;
    private CancellationTokenSource? _scanCts;
    private IReadOnlyList<ScannedFileInfo> _allScannedFiles = [];
    private bool _disposed;

    public OrganizePageViewModel(ILocalizer loc, IPlatformServices platform)
    {
        _loc = loc;
        _platform = platform;

        SizeFilters =
        [
            new Choice<long>("0", loc["organize.size_any"]),
            new Choice<long>("1048576", "≥ 1 MB"),
            new Choice<long>("10485760", "≥ 10 MB"),
            new Choice<long>("104857600", "≥ 100 MB"),
        ];
        _selectedSizeFilter = SizeFilters[0];

        DateFilters =
        [
            new Choice<int>(0, loc["organize.date_any"]),
            new Choice<int>(7, loc["organize.date_7d"]),
            new Choice<int>(30, loc["organize.date_30d"]),
            new Choice<int>(365, loc["organize.date_1y"]),
        ];
        _selectedDateFilter = DateFilters[0];

        ExtensionFilters.Add(new Choice<string>("all", loc["organize.ext_all"]));
        _selectedExtensionFilter = ExtensionFilters[0];
    }

    public string Title => _loc["organize.title"];
    public string Subtitle => _loc["organize.subtitle"];

    public ObservableCollection<string> Folders { get; } = [];
    public bool HasFolders => Folders.Count > 0;
    public bool CanScan => Folders.Count > 0 && !IsScanning;

    [ObservableProperty] private bool _includeSubfolders = true;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFilesTab))]
    private bool _isDuplicatesTab = true;

    public bool IsFilesTab => !IsDuplicatesTab;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanScan))]
    private bool _isScanning;

    [ObservableProperty] private string _scanStatus = "";
    [ObservableProperty] private bool _hasScanned;

    // Duplicate Finder state
    public ObservableCollection<DuplicateGroupViewModel> DuplicateGroups { get; } = [];
    public bool HasDuplicateGroups => DuplicateGroups.Count > 0;
    public bool NoDuplicatesFound => HasScanned && DuplicateGroups.Count == 0 && !IsScanning;

    [ObservableProperty] private int _filesScannedCount;
    [ObservableProperty] private int _duplicateGroupCount;
    [ObservableProperty] private string _wastedSpaceText = "0 B";
    [ObservableProperty] private string _totalStorageText = "0 B";
    [ObservableProperty] private int _selectedDuplicateCount;
    [ObservableProperty] private string _selectedDuplicateSizeText = "0 B";
    [ObservableProperty] private bool _hasSelectedDuplicates;
    [ObservableProperty] private bool _isConfirmingDuplicateTrash;
    [ObservableProperty] private bool _allCopiesWarningInSelection;

    // Folder Explorer & Insights state
    public ObservableCollection<TypeBreakdownItem> TypeBreakdown { get; } = [];
    public ObservableCollection<ScannedFileViewModel> FilteredFiles { get; } = [];
    public ObservableCollection<Choice<string>> ExtensionFilters { get; } = [];
    public IReadOnlyList<Choice<long>> SizeFilters { get; }
    public IReadOnlyList<Choice<int>> DateFilters { get; }

    [ObservableProperty] private string _search = "";
    [ObservableProperty] private Choice<string> _selectedExtensionFilter;
    [ObservableProperty] private Choice<long> _selectedSizeFilter;
    [ObservableProperty] private Choice<int> _selectedDateFilter;
    [ObservableProperty] private int _selectedExplorerCount;
    [ObservableProperty] private bool _hasSelectedExplorerFiles;
    [ObservableProperty] private bool _isConfirmingExplorerTrash;

    // Rename & Move state (explicit user action only)
    [ObservableProperty] private string _renameNewName = "";
    [ObservableProperty] private string _actionBanner = "";
    public bool HasActionBanner => !string.IsNullOrWhiteSpace(ActionBanner);

    public ObservableCollection<string> InaccessiblePaths { get; } = [];
    public bool HasInaccessiblePaths => InaccessiblePaths.Count > 0;

    partial void OnActionBannerChanged(string value) => OnPropertyChanged(nameof(HasActionBanner));
    partial void OnSearchChanged(string value) => ApplyExplorerFilters();

    partial void OnSelectedExtensionFilterChanged(Choice<string>? oldValue, Choice<string> newValue)
    {
        if (!Choices.Restore(oldValue, newValue, v => SelectedExtensionFilter = v))
            ApplyExplorerFilters();
    }

    partial void OnSelectedSizeFilterChanged(Choice<long>? oldValue, Choice<long> newValue)
    {
        if (!Choices.Restore(oldValue, newValue, v => SelectedSizeFilter = v))
            ApplyExplorerFilters();
    }

    partial void OnSelectedDateFilterChanged(Choice<int>? oldValue, Choice<int> newValue)
    {
        if (!Choices.Restore(oldValue, newValue, v => SelectedDateFilter = v))
            ApplyExplorerFilters();
    }

    [RelayCommand]
    private void ShowDuplicatesTab() => IsDuplicatesTab = true;

    [RelayCommand]
    private void ShowFilesTab() => IsDuplicatesTab = false;

    public void AddFolders(IEnumerable<string> paths)
    {
        var existing = Folders.ToHashSet(FileSystemPaths.Comparer);
        var added = false;
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
                continue;
            var full = Path.GetFullPath(path);
            if (existing.Add(full))
            {
                Folders.Add(full);
                added = true;
            }
        }
        if (added)
        {
            OnPropertyChanged(nameof(HasFolders));
            OnPropertyChanged(nameof(CanScan));
        }
    }

    [RelayCommand]
    private void RemoveFolder(string? folder)
    {
        if (folder is null || IsScanning)
            return;
        Folders.Remove(folder);
        OnPropertyChanged(nameof(HasFolders));
        OnPropertyChanged(nameof(CanScan));
    }

    [RelayCommand]
    private async Task ScanAsync()
    {
        if (!CanScan)
            return;

        _scanCts?.Cancel();
        _scanCts?.Dispose();
        var cts = _scanCts = new CancellationTokenSource();

        IsScanning = true;
        HasScanned = false;
        IsConfirmingDuplicateTrash = false;
        IsConfirmingExplorerTrash = false;
        ActionBanner = "";
        ScanStatus = _loc["organize.scanning"];
        DuplicateGroups.Clear();
        TypeBreakdown.Clear();
        FilteredFiles.Clear();
        InaccessiblePaths.Clear();

        try
        {
            var roots = Folders.ToList();
            var progress = new Progress<DuplicateScanProgress>(p => ScanStatus = p.StatusText);

            var dupTask = DuplicateFinder.ScanAsync(
                new DuplicateScanOptions(roots, IncludeSubfolders), progress, cts.Token);
            var folderTask = FolderAnalyzer.ScanAsync(
                roots, IncludeSubfolders, cancellationToken: cts.Token);

            await Task.WhenAll(dupTask, folderTask);
            if (cts.IsCancellationRequested)
                return;

            var dupResult = await dupTask;
            var folderResult = await folderTask;

            FilesScannedCount = dupResult.FilesScanned;
            DuplicateGroupCount = dupResult.Groups.Count;
            WastedSpaceText = DashboardStats.FormatBytes(dupResult.WastedBytes);
            TotalStorageText = DashboardStats.FormatBytes(folderResult.TotalBytes);

            foreach (var group in dupResult.Groups)
                DuplicateGroups.Add(new DuplicateGroupViewModel(group, _loc, RefreshDuplicateSelection));

            foreach (var stat in folderResult.Breakdown)
                TypeBreakdown.Add(new TypeBreakdownItem(stat, folderResult.TotalBytes));

            _allScannedFiles = folderResult.Files;
            RefreshExtensionFilters();
            ApplyExplorerFilters();

            foreach (var bad in dupResult.InaccessiblePaths.Concat(folderResult.InaccessiblePaths).Distinct(FileSystemPaths.Comparer).Take(50))
                InaccessiblePaths.Add(bad);

            HasScanned = true;
            ScanStatus = _loc.Format("organize.scan_done", dupResult.FilesScanned, dupResult.Groups.Count);
            NotifyScanProperties();
        }
        catch (OperationCanceledException)
        {
            ScanStatus = _loc["toast.cancelled"];
        }
        catch (Exception ex)
        {
            ActionBanner = ex.Message;
        }
        finally
        {
            IsScanning = false;
        }
    }

    [RelayCommand]
    private void CancelScan() => _scanCts?.Cancel();

    [RelayCommand]
    private void RequestTrashSelectedDuplicates()
    {
        if (SelectedDuplicateCount > 0)
            IsConfirmingDuplicateTrash = true;
    }

    [RelayCommand]
    private void CancelTrashSelectedDuplicates() => IsConfirmingDuplicateTrash = false;

    [RelayCommand]
    private async Task ConfirmTrashSelectedDuplicatesAsync()
    {
        IsConfirmingDuplicateTrash = false;
        var selected = DuplicateGroups
            .SelectMany(g => g.Copies.Where(c => c.IsSelected).Select(c => (Group: g, Copy: c)))
            .ToList();
        if (selected.Count == 0)
            return;

        var moved = 0;
        var errors = new List<string>();
        await Task.Run(() =>
        {
            foreach (var (_, copy) in selected)
            {
                if (!File.Exists(copy.FullPath))
                    continue;
                if (_platform.MoveToTrash(copy.FullPath) is { } refusal)
                    errors.Add($"{copy.FileName}: {_loc[refusal.ReasonKey]}");
                else
                    moved++;
            }
        });

        foreach (var (group, copy) in selected)
        {
            if (!File.Exists(copy.FullPath))
                group.Copies.Remove(copy);
        }
        foreach (var group in DuplicateGroups.Where(g => g.Copies.Count < 2).ToList())
            DuplicateGroups.Remove(group);

        DuplicateGroupCount = DuplicateGroups.Count;
        WastedSpaceText = DashboardStats.FormatBytes(DuplicateGroups.Sum(g => g.Group.WastedBytes));
        RefreshDuplicateSelection();
        NotifyScanProperties();

        ActionBanner = errors.Count == 0
            ? _loc.Format("organize.trashed_count", moved)
            : _loc.Format("organize.trashed_partial", moved, errors.Count, errors[0]);
    }

    [RelayCommand]
    private void RequestTrashExplorerSelected()
    {
        if (SelectedExplorerCount > 0)
            IsConfirmingExplorerTrash = true;
    }

    [RelayCommand]
    private void CancelTrashExplorerSelected() => IsConfirmingExplorerTrash = false;

    [RelayCommand]
    private async Task ConfirmTrashExplorerSelectedAsync()
    {
        IsConfirmingExplorerTrash = false;
        var selected = FilteredFiles.Where(f => f.IsSelected).ToList();
        if (selected.Count == 0)
            return;

        var moved = 0;
        var errors = new List<string>();
        await Task.Run(() =>
        {
            foreach (var item in selected)
            {
                if (!File.Exists(item.FullPath))
                    continue;
                if (_platform.MoveToTrash(item.FullPath) is { } refusal)
                    errors.Add($"{item.Name}: {_loc[refusal.ReasonKey]}");
                else
                    moved++;
            }
        });

        var removedPaths = selected.Where(s => !File.Exists(s.FullPath)).Select(s => s.FullPath).ToHashSet(FileSystemPaths.Comparer);
        _allScannedFiles = _allScannedFiles.Where(f => !removedPaths.Contains(f.FullPath)).ToList();
        ApplyExplorerFilters();

        ActionBanner = errors.Count == 0
            ? _loc.Format("organize.trashed_count", moved)
            : _loc.Format("organize.trashed_partial", moved, errors.Count, errors[0]);
    }

    public async Task MoveSelectedFilesToFolderAsync(string targetFolder)
    {
        if (string.IsNullOrWhiteSpace(targetFolder) || !Directory.Exists(targetFolder))
            return;
        var selected = FilteredFiles.Where(f => f.IsSelected).ToList();
        if (selected.Count == 0)
            return;

        var moved = 0;
        var errors = new List<string>();
        var updatedList = _allScannedFiles.ToList();

        await Task.Run(() =>
        {
            foreach (var item in selected)
            {
                if (!File.Exists(item.FullPath))
                    continue;
                try
                {
                    var dest = UniqueDestination(Path.Combine(targetFolder, item.Name));
                    File.Move(item.FullPath, dest);
                    moved++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    errors.Add($"{item.Name}: {ex.Message}");
                }
            }
        });

        // Re-apply moved paths or drop those moved out of scanned folders
        _allScannedFiles = updatedList.Where(f => File.Exists(f.FullPath)).ToList();
        ApplyExplorerFilters();
        ActionBanner = errors.Count == 0
            ? _loc.Format("organize.moved_count", moved, targetFolder)
            : $"{moved} moved; {errors.Count} failed ({errors[0]})";
    }

    [RelayCommand]
    private void RenameSelectedFile()
    {
        var selected = FilteredFiles.Where(f => f.IsSelected).ToList();
        if (selected.Count != 1)
        {
            ActionBanner = _loc["organize.rename_select_one"];
            return;
        }

        var target = selected[0];
        var newName = RenameNewName.Trim();
        if (string.IsNullOrWhiteSpace(newName) || newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            ActionBanner = _loc["organize.rename_invalid"];
            return;
        }

        var dir = Path.GetDirectoryName(target.FullPath)!;
        var dest = Path.Combine(dir, newName);
        if (File.Exists(dest))
        {
            ActionBanner = _loc["organize.rename_exists"];
            return;
        }

        try
        {
            File.Move(target.FullPath, dest);
            var idx = _allScannedFiles.ToList().FindIndex(f => FileSystemPaths.Comparer.Equals(f.FullPath, target.FullPath));
            if (idx >= 0)
            {
                var list = _allScannedFiles.ToList();
                var old = list[idx];
                list[idx] = old with { FullPath = dest, Name = newName, Extension = Path.GetExtension(dest).TrimStart('.').ToLowerInvariant() };
                _allScannedFiles = list;
            }
            RenameNewName = "";
            ApplyExplorerFilters();
            ActionBanner = _loc.Format("organize.renamed_ok", newName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ActionBanner = ex.Message;
        }
    }

    private void RefreshDuplicateSelection()
    {
        var selected = DuplicateGroups.SelectMany(g => g.Copies).Where(c => c.IsSelected).ToList();
        SelectedDuplicateCount = selected.Count;
        SelectedDuplicateSizeText = DashboardStats.FormatBytes(selected.Sum(c => c.Item.SizeBytes));
        HasSelectedDuplicates = selected.Count > 0;
        AllCopiesWarningInSelection = DuplicateGroups.Any(g => g.AllCopiesSelectedWarning);
        if (!HasSelectedDuplicates)
            IsConfirmingDuplicateTrash = false;
    }

    private void RefreshExtensionFilters()
    {
        var prev = SelectedExtensionFilter?.Value;
        var exts = _allScannedFiles
            .Select(f => f.Extension)
            .Where(e => !string.IsNullOrWhiteSpace(e))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(e => e, StringComparer.OrdinalIgnoreCase)
            .ToList();

        ExtensionFilters.Clear();
        ExtensionFilters.Add(new Choice<string>("all", _loc["organize.ext_all"]));
        foreach (var ext in exts)
            ExtensionFilters.Add(new Choice<string>(ext, "." + ext.ToUpperInvariant()));

        SelectedExtensionFilter = (prev is not null ? ExtensionFilters.FirstOrDefault(e => e.Value == prev) : null)
                                  ?? ExtensionFilters[0];
    }

    private void ApplyExplorerFilters()
    {
        var minBytes = long.TryParse(SelectedSizeFilter?.Value, out var parsed) && parsed > 0 ? parsed : (long?)null;
        var days = SelectedDateFilter?.Value ?? 0;
        DateTime? modifiedAfter = days > 0 ? DateTime.UtcNow.AddDays(-days) : null;

        var filtered = FolderAnalyzer.Filter(
            _allScannedFiles,
            Search,
            SelectedExtensionFilter?.Value,
            minBytes,
            modifiedAfterUtc: modifiedAfter);

        FilteredFiles.Clear();
        foreach (var file in filtered.Take(500))
            FilteredFiles.Add(new ScannedFileViewModel(file, _platform, RefreshExplorerSelection));
        RefreshExplorerSelection();
    }

    private void RefreshExplorerSelection()
    {
        var selected = FilteredFiles.Where(f => f.IsSelected).ToList();
        SelectedExplorerCount = selected.Count;
        HasSelectedExplorerFiles = selected.Count > 0;
        if (selected.Count == 1 && string.IsNullOrWhiteSpace(RenameNewName))
            RenameNewName = selected[0].Name;
        if (!HasSelectedExplorerFiles)
            IsConfirmingExplorerTrash = false;
    }

    private void NotifyScanProperties()
    {
        OnPropertyChanged(nameof(HasDuplicateGroups));
        OnPropertyChanged(nameof(NoDuplicatesFound));
        OnPropertyChanged(nameof(HasInaccessiblePaths));
    }

    private static string UniqueDestination(string path)
    {
        if (!File.Exists(path))
            return path;
        var dir = Path.GetDirectoryName(path)!;
        var stem = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (var i = 2; ; i++)
        {
            var candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate))
                return candidate;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _scanCts?.Cancel();
        _scanCts?.Dispose();
    }
}
