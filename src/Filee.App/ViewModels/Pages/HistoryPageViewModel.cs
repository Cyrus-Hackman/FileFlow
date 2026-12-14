// Conversion History workspace: search, filter by file type and status, sort by date, repeat conversions,
// open output folders, and clear history with explicit confirmation.

using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Filee.App.Services;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.History;
using Filee.Core.Localization;
using Filee.Core.Platform;
using Filee.Core.Settings;

namespace Filee.App.ViewModels.Pages;

public enum HistoryStatusFilter
{
    All,
    Completed,
    Failed,
    Cancelled,
}

public enum HistorySortOrder
{
    NewestFirst,
    OldestFirst,
}

public sealed partial class HistoryRecordViewModel : ObservableObject
{
    private readonly HistoryEntry _entry;
    private readonly ILocalizer _loc;
    private readonly IPlatformServices _platform;
    private readonly ConversionService? _conversions;
    private readonly UserDataStore _store;
    private readonly Action<string>? _notify;
    private readonly string? _output;

    public HistoryRecordViewModel(
        HistoryEntry entry,
        ILocalizer loc,
        IPlatformServices platform,
        UserDataStore store,
        ConversionService? conversions = null,
        Action<string>? notify = null)
    {
        _entry = entry;
        _loc = loc;
        _platform = platform;
        _store = store;
        _conversions = conversions;
        _notify = notify;

        _output = entry.Outputs.FirstOrDefault(ConversionService.Exists);
        InputFileName = entry.Sources.Count switch
        {
            0 => loc["history.no_input"],
            1 => Path.GetFileName(entry.Sources[0]),
            _ => $"{Path.GetFileName(entry.Sources[0])} (+{entry.Sources.Count - 1})",
        };
        OutputFileName = entry.Outputs.Count switch
        {
            0 => "—",
            1 => Path.GetFileName(entry.Outputs[0]),
            _ => $"{Path.GetFileName(entry.Outputs[0])} (+{entry.Outputs.Count - 1})",
        };

        SourceFormat = !string.IsNullOrWhiteSpace(entry.SourceFormat)
            ? entry.SourceFormat
            : InferExt(entry.Sources.FirstOrDefault());
        TargetFormat = !string.IsNullOrWhiteSpace(entry.TargetFormat)
            ? entry.TargetFormat
            : InferExt(entry.Outputs.FirstOrDefault() ?? _output);
        FormatFlow = !string.IsNullOrWhiteSpace(SourceFormat) && !string.IsNullOrWhiteSpace(TargetFormat)
            ? $"{SourceFormat} → {TargetFormat}"
            : (!string.IsNullOrWhiteSpace(TargetFormat) ? TargetFormat : SourceFormat);

        DateText = entry.FinishedAt.ToString("g");
        OutputLocation = _output is not null
            ? (Directory.Exists(_output) ? _output : Path.GetDirectoryName(_output) ?? "")
            : (entry.Outputs.FirstOrDefault() is { } p ? Path.GetDirectoryName(p) ?? "" : "—");

        var srcBytes = entry.SourceBytes > 0 ? entry.SourceBytes : SumExisting(entry.Sources);
        var outBytes = entry.OutputBytes > 0 ? entry.OutputBytes : SumExisting(entry.Outputs);
        OriginalSizeText = srcBytes > 0 ? DashboardStats.FormatBytes(srcBytes) : "—";
        ResultingSizeText = outBytes > 0 ? DashboardStats.FormatBytes(outBytes) : "—";
        HasSizeComparison = srcBytes > 0 && outBytes > 0;

        Failures = entry.Failures.Count > 0
            ? entry.Failures.Select(f => new FailureItem(Path.GetFileName(f.Source), FailureText.Reason(loc, f.ErrorKey, f.ErrorDetail))).ToList()
            : entry.Errors.Select(line => FailureText.FromLegacy(loc, line)).ToList();
        HasErrors = Failures.Count > 0 || entry.State == JobState.Failed;
        IsCancelled = entry.State == JobState.Cancelled;
        IsCompleted = !HasErrors && !IsCancelled;

        StatusText = entry.State switch
        {
            JobState.Completed => loc["toast.done"],
            JobState.CompletedWithErrors => loc["history.status_partial"],
            JobState.Failed => loc["toast.failed"],
            JobState.Cancelled => loc["toast.cancelled"],
            _ => entry.State.ToString(),
        };

        HasOutputs = _output is not null;
        CanOpenFile = _output is not null && FormatRegistry.Detect(_output) is not null && !FormatRegistry.IsProgram(_output);
        CanRepeat = conversions is not null && entry.Sources.Any(ConversionService.Exists)
            && (!string.IsNullOrWhiteSpace(entry.TargetFormat) || entry.Preset is not null || !string.IsNullOrWhiteSpace(entry.PresetId));
        PresetTitle = HistoryItemViewModel.NameOf(entry, loc);
    }

    public string InputFileName { get; }
    public string OutputFileName { get; }
    public string PresetTitle { get; }
    public string SourceFormat { get; }
    public string TargetFormat { get; }
    public string FormatFlow { get; }
    public string DateText { get; }
    public string OutputLocation { get; }
    public string OriginalSizeText { get; }
    public string ResultingSizeText { get; }
    public bool HasSizeComparison { get; }
    public string StatusText { get; }
    public bool IsCompleted { get; }
    public bool HasErrors { get; }
    public bool IsCancelled { get; }
    public bool HasOutputs { get; }
    public bool CanOpenFile { get; }
    public bool CanRepeat { get; }
    public IReadOnlyList<FailureItem> Failures { get; }
    public bool HasFailures => Failures.Count > 0;

    [ObservableProperty] private bool _showFailures;

    [RelayCommand]
    private void ToggleFailures() => ShowFailures = !ShowFailures;

    [RelayCommand]
    private void RepeatConversion()
    {
        if (_conversions is null)
            return;
        var started = _conversions.Repeat(_entry);
        if (started is null)
            _notify?.Invoke(_loc["history.repeat_unavailable"]);
        else
            _notify?.Invoke(_loc["history.repeat_started"]);
    }

    [RelayCommand]
    private void OpenFile()
    {
        if (CanOpenFile && _output is not null && File.Exists(_output))
            _platform.OpenFile(_output);
    }

    [RelayCommand]
    private void OpenFolder()
    {
        if (_output is not null && ConversionService.Exists(_output))
            _platform.RevealInFileManager(_output);
        else if (Directory.Exists(OutputLocation))
            _platform.RevealInFileManager(OutputLocation);
    }

    [RelayCommand]
    private void Remove() => _store.RemoveHistory(_entry);

    private static string InferExt(string? path) =>
        string.IsNullOrWhiteSpace(path) ? "" : Path.GetExtension(path).TrimStart('.').ToUpperInvariant();

    private static long SumExisting(IEnumerable<string> paths)
    {
        long total = 0;
        foreach (var path in paths)
        {
            if (File.Exists(path))
            {
                try { total += new FileInfo(path).Length; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        return total;
    }
}

public sealed partial class HistoryPageViewModel : ObservableObject, IDisposable, ISearchablePage
{
    private readonly UserDataStore _store;
    private readonly ILocalizer _loc;
    private readonly IPlatformServices _platform;
    private readonly ConversionService? _conversions;
    private bool _disposed;

    public HistoryPageViewModel(
        UserDataStore store,
        ILocalizer loc,
        IPlatformServices platform,
        ConversionService? conversions = null)
    {
        _store = store;
        _loc = loc;
        _platform = platform;
        _conversions = conversions;

        TypeFilters =
        [
            new Choice<string>("all", loc["history.filter_all_types"]),
            new Choice<string>("Image", loc["history.type_image"]),
            new Choice<string>("Pdf", "PDF"),
            new Choice<string>("Document", loc["history.type_document"]),
            new Choice<string>("Video", loc["history.type_video"]),
            new Choice<string>("Audio", loc["history.type_audio"]),
            new Choice<string>("Archive", loc["history.type_archive"]),
        ];
        _selectedTypeFilter = TypeFilters[0];

        StatusFilters =
        [
            new Choice<HistoryStatusFilter>(HistoryStatusFilter.All, loc["history.status_all"]),
            new Choice<HistoryStatusFilter>(HistoryStatusFilter.Completed, loc["toast.done"]),
            new Choice<HistoryStatusFilter>(HistoryStatusFilter.Failed, loc["toast.failed"]),
            new Choice<HistoryStatusFilter>(HistoryStatusFilter.Cancelled, loc["toast.cancelled"]),
        ];
        _selectedStatusFilter = StatusFilters[0];

        SortOrders =
        [
            new Choice<HistorySortOrder>(HistorySortOrder.NewestFirst, loc["history.sort_newest"]),
            new Choice<HistorySortOrder>(HistorySortOrder.OldestFirst, loc["history.sort_oldest"]),
        ];
        _selectedSortOrder = SortOrders[0];

        _store.HistoryChanged += OnHistoryChanged;
        Reload();
    }

    public string Title => _loc["history.title"];
    public string Subtitle => _loc["history.subtitle"];

    public ObservableCollection<HistoryRecordViewModel> Records { get; } = [];
    public IReadOnlyList<Choice<string>> TypeFilters { get; }
    public IReadOnlyList<Choice<HistoryStatusFilter>> StatusFilters { get; }
    public IReadOnlyList<Choice<HistorySortOrder>> SortOrders { get; }

    [ObservableProperty] private string _search = "";
    [ObservableProperty] private Choice<string> _selectedTypeFilter;
    [ObservableProperty] private Choice<HistoryStatusFilter> _selectedStatusFilter;
    [ObservableProperty] private Choice<HistorySortOrder> _selectedSortOrder;
    [ObservableProperty] private bool _isEmpty;
    [ObservableProperty] private bool _noMatches;
    [ObservableProperty] private bool _isConfirmingClear;
    [ObservableProperty] private string _statusBanner = "";
    public bool HasStatusBanner => !string.IsNullOrWhiteSpace(StatusBanner);
    public bool HasRecords => !IsEmpty;

    partial void OnSearchChanged(string value) => Reload();

    partial void OnSelectedTypeFilterChanged(Choice<string>? oldValue, Choice<string> newValue)
    {
        if (!Choices.Restore(oldValue, newValue, v => SelectedTypeFilter = v))
            Reload();
    }

    partial void OnSelectedStatusFilterChanged(Choice<HistoryStatusFilter>? oldValue, Choice<HistoryStatusFilter> newValue)
    {
        if (!Choices.Restore(oldValue, newValue, v => SelectedStatusFilter = v))
            Reload();
    }

    partial void OnSelectedSortOrderChanged(Choice<HistorySortOrder>? oldValue, Choice<HistorySortOrder> newValue)
    {
        if (!Choices.Restore(oldValue, newValue, v => SelectedSortOrder = v))
            Reload();
    }

    partial void OnStatusBannerChanged(string value) => OnPropertyChanged(nameof(HasStatusBanner));

    [RelayCommand]
    private void RequestClear()
    {
        if (_store.History.Count == 0)
            return;
        IsConfirmingClear = true;
    }

    [RelayCommand]
    private void CancelClear() => IsConfirmingClear = false;

    [RelayCommand]
    private void ConfirmClear()
    {
        IsConfirmingClear = false;
        Search = "";
        _store.ClearHistory();
        Reload();
    }

    private void OnHistoryChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(Reload);

    internal void Reload()
    {
        var query = Search.Trim();
        var type = SelectedTypeFilter.Value;
        var status = SelectedStatusFilter.Value;
        var sort = SelectedSortOrder.Value;

        IEnumerable<HistoryEntry> filtered = _store.History.Where(entry =>
            (query.Length == 0 || MatchesSearch(entry, query, _loc))
            && MatchesType(entry, type)
            && MatchesStatus(entry, status));

        filtered = sort == HistorySortOrder.OldestFirst
            ? filtered.OrderBy(e => e.FinishedAt)
            : filtered.OrderByDescending(e => e.FinishedAt);

        Records.Clear();
        foreach (var entry in filtered)
            Records.Add(new HistoryRecordViewModel(entry, _loc, _platform, _store, _conversions, msg => StatusBanner = msg));

        IsEmpty = _store.History.Count == 0;
        NoMatches = !IsEmpty && Records.Count == 0;
        OnPropertyChanged(nameof(HasRecords));
        if (IsEmpty)
            IsConfirmingClear = false;
    }

    private static bool MatchesSearch(HistoryEntry entry, string query, ILocalizer loc)
    {
        return Contains(HistoryItemViewModel.NameOf(entry, loc))
               || Contains(entry.PresetName)
               || Contains(entry.SourceFormat)
               || Contains(entry.TargetFormat)
               || entry.Sources.Any(s => Contains(Path.GetFileName(s)))
               || entry.Outputs.Any(o => Contains(Path.GetFileName(o)));

        bool Contains(string? value) => value?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true;
    }

    private static bool MatchesType(HistoryEntry entry, string typeFilter)
    {
        if (typeFilter == "all")
            return true;

        var category = ResolveCategory(entry);
        return string.Equals(category?.ToString(), typeFilter, StringComparison.OrdinalIgnoreCase);
    }

    private static FormatCategory? ResolveCategory(HistoryEntry entry)
    {
        foreach (var path in entry.Sources.Concat(entry.Outputs))
        {
            if (FormatRegistry.Detect(path) is { } fmt)
                return fmt.Category;
        }
        if (!string.IsNullOrWhiteSpace(entry.TargetFormat) && FormatRegistry.FindById(entry.TargetFormat.ToLowerInvariant()) is { } targetFmt)
            return targetFmt.Category;
        if (!string.IsNullOrWhiteSpace(entry.SourceFormat) && FormatRegistry.FindById(entry.SourceFormat.ToLowerInvariant()) is { } srcFmt)
            return srcFmt.Category;
        return null;
    }

    private static bool MatchesStatus(HistoryEntry entry, HistoryStatusFilter filter) => filter switch
    {
        HistoryStatusFilter.Completed => entry.State is JobState.Completed or JobState.CompletedWithErrors,
        HistoryStatusFilter.Failed => entry.State == JobState.Failed,
        HistoryStatusFilter.Cancelled => entry.State == JobState.Cancelled,
        _ => true,
    };

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _store.HistoryChanged -= OnHistoryChanged;
    }
}
