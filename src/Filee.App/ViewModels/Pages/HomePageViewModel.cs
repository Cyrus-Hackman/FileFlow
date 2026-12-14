// FileFlow Home Dashboard: welcome banner, real usage statistics, quick actions, drop zone, staged queue, and recent activity.

using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using Avalonia.Media.Imaging;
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

public sealed partial class HistoryItemViewModel : ObservableObject
{
    private readonly HistoryEntry _entry;
    private readonly ILocalizer _loc;
    private readonly IPlatformServices _platform;
    private readonly ConversionService? _conversions;
    private readonly UserDataStore? _store;

    /// <summary>The first output still on disk (the one the buttons open), or null.</summary>
    private readonly string? _output;

    public HistoryItemViewModel(HistoryEntry entry, ILocalizer loc, IPlatformServices platform, ConversionService? conversions = null,
        UserDataStore? store = null)
    {
        _entry = entry;
        _loc = loc;
        _platform = platform;
        _conversions = conversions;
        _store = store;
        Title = NameOf(entry, loc);
        Subtitle = entry.Sources.Count == 1 ? Path.GetFileName(entry.Sources[0]) : loc.Format("home.files", entry.Sources.Count);
        PrimaryFileName = entry.Sources.Count > 0 ? Path.GetFileName(entry.Sources[0]) : Title;
        Time = entry.FinishedAt.Date == DateTime.Today ? entry.FinishedAt.ToString("t") : entry.FinishedAt.ToString("d");
        FullDate = entry.FinishedAt.ToString("g");
        Failures = entry.Failures.Count > 0
            ? entry.Failures.Select(f => new FailureItem(Path.GetFileName(f.Source), FailureText.Reason(loc, f.ErrorKey, f.ErrorDetail))).ToList()
            : entry.Errors.Select(line => FailureText.FromLegacy(loc, line)).ToList();
        HasErrors = Failures.Count > 0 || entry.State == JobState.Failed;
        FailureSummary = loc.Format("home.failed_files", Failures.Count);
        _output = entry.Outputs.FirstOrDefault(ConversionService.Exists);
        HasOutputs = _output is not null;
        // Only a file of a format FileFlow knows is opened (never a program a changed history could point to);
        // an output folder ("Extract") opens in the file manager.
        CanOpen = _output is not null && (FormatRegistry.Detect(_output) is not null && !FormatRegistry.IsProgram(_output)
                                          || Directory.Exists(_output));
        CanOpenWith = CanOpen && platform.SupportsOpenWith && !Directory.Exists(_output!);

        // The card shows the result: its picture when it is one, else its format. A job without results shows a source.
        var shown = _output ?? entry.Outputs.FirstOrDefault() ?? entry.Sources.FirstOrDefault();
        var extension = shown is null ? "" : Path.GetExtension(shown).TrimStart('.').ToUpperInvariant();
        FormatBadge = extension.Length > 4 ? extension[..4] : extension;
        var picture = _output ?? entry.Sources.FirstOrDefault(s => HistoryThumbnails.CanShow(s) && ConversionService.Exists(s));
        ThumbnailSource = picture is not null && HistoryThumbnails.CanShow(picture) ? picture : null;
        CanRetry = conversions is not null && entry.Preset is not null && entry.Failures.Any(f => ConversionService.Exists(f.Source));
        CanUndo = store is not null && UndoLeft();
        UndoneText = entry.Undone ? loc[entry.OriginalsInTrash ? "home.undone_original" : "home.undone"] : "";

        SourceFormatText = !string.IsNullOrWhiteSpace(entry.SourceFormat)
            ? entry.SourceFormat
            : InferExtension(entry.Sources.FirstOrDefault());
        TargetFormatText = !string.IsNullOrWhiteSpace(entry.TargetFormat)
            ? entry.TargetFormat
            : InferExtension(entry.Outputs.FirstOrDefault() ?? _output);
        FormatFlowText = !string.IsNullOrWhiteSpace(SourceFormatText) && !string.IsNullOrWhiteSpace(TargetFormatText)
            ? $"{SourceFormatText} → {TargetFormatText}"
            : (!string.IsNullOrWhiteSpace(TargetFormatText) ? TargetFormatText : SourceFormatText);
        HasFormatFlow = !string.IsNullOrWhiteSpace(FormatFlowText);

        var actualOutputBytes = entry.OutputBytes > 0
            ? entry.OutputBytes
            : (_output is not null && File.Exists(_output) ? SafeSize(_output) : 0);
        OutputSizeText = actualOutputBytes > 0 ? DashboardStats.FormatBytes(actualOutputBytes) : "";
        HasOutputSize = OutputSizeText.Length > 0;

        StatusLabel = entry.State switch
        {
            JobState.Completed => loc["toast.done"],
            JobState.CompletedWithErrors => loc["toast.done"],
            JobState.Cancelled => loc["toast.cancelled"],
            JobState.Failed => loc["toast.failed"],
            _ => entry.State.ToString(),
        };
    }

    private static string InferExtension(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "";
        return Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
    }

    private static long SafeSize(string path)
    {
        try { return new FileInfo(path).Length; }
        catch (IOException) { return 0; }
        catch (UnauthorizedAccessException) { return 0; }
    }

    /// <summary>The preset's name in the language FileFlow is in now when it is a built-in one, else as it was saved.</summary>
    internal static string NameOf(HistoryEntry entry, ILocalizer loc) =>
        entry.PresetNameKey is { } key && loc[key] is var name && name != key ? name : entry.PresetName;

    /// <summary>
    /// Undo (#553) is offered while the results not moved yet are all as the job left them, so a file changed since is
    /// never moved; after an Undo that stopped half-way, for the ones it didn't get to.
    /// </summary>
    private bool UndoLeft() =>
        !_entry.Undone && _entry.Undoable.Where(o => !o.Trashed).ToList() is { Count: > 0 } left && left.All(o => o.Unchanged());

    public string Title { get; }
    public string Subtitle { get; }
    public string PrimaryFileName { get; }
    public string Time { get; }
    public string FullDate { get; }
    public string SourceFormatText { get; }
    public string TargetFormatText { get; }
    public string FormatFlowText { get; }
    public bool HasFormatFlow { get; }
    public string OutputSizeText { get; }
    public bool HasOutputSize { get; }
    public string StatusLabel { get; }
    public bool HasErrors { get; }
    public bool HasOutputs { get; }

    /// <summary>"Open file": the output is a file of a format FileFlow knows, or an output folder.</summary>
    public bool CanOpen { get; }

    /// <summary>"Open with": an output file, on a system with an "Open with" dialog.</summary>
    public bool CanOpenWith { get; }

    /// <summary>The picture the card shows, loaded in the background (<see cref="HomePageViewModel"/>); null until then.</summary>
    internal string? ThumbnailSource { get; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasThumbnail))] private Bitmap? _thumbnail;

    public bool HasThumbnail => Thumbnail is not null;

    /// <summary>The result's extension ("PNG"), shown when there is no picture; empty when it has none.</summary>
    public string FormatBadge { get; }

    public bool HasFormatBadge => FormatBadge.Length > 0;

    /// <summary>The files that failed and why.</summary>
    public IReadOnlyList<FailureItem> Failures { get; }

    public bool HasFailures => Failures.Count > 0;

    /// <summary>"2 files failed": the button that shows the list.</summary>
    public string FailureSummary { get; }

    public bool CanRetry { get; }

    [ObservableProperty] private bool _showFailures;

    [RelayCommand]
    private void ToggleFailures() => ShowFailures = !ShowFailures;

    /// <summary>Converts the failed files again the way the job ran them; progress shows in the toast.</summary>
    [RelayCommand]
    private void Retry()
    {
        if (_conversions is not null && _entry.Preset is not null)
            _conversions.Retry(_entry.Failures.Select(f => f.Source), _entry.Preset, _entry.WatchRuleId);
    }

    [ObservableProperty] private bool _canUndo;

    /// <summary>"Undone: the results are in the Recycle Bin / Trash", or empty.</summary>
    public string UndoneText { get; }

    public bool IsUndone => UndoneText.Length > 0;

    /// <summary>Why a result couldn't be moved to the Recycle Bin / Trash, or empty.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasUndoError))] private string _undoError = "";

    public bool HasUndoError => UndoError.Length > 0;

    [RelayCommand]
    private async Task UndoAsync()
    {
        if (!CanUndo || _store is null)
            return;
        UndoError = "";
        var left = _entry.Undoable.Where(o => !o.Trashed).ToList();
        if (left.FirstOrDefault(o => !o.Unchanged()) is { } changed)
        {
            Refused(changed, new TrashRefusal("trash.changed"));
            return;
        }
        var refused = await Task.Run(() =>
        {
            foreach (var output in left)
            {
                if (_platform.MoveToTrash(output.Path) is { } refusal)
                    return (output, refusal);
                output.Trashed = true;
            }
            return default((HistoryOutput, TrashRefusal)?);
        });
        if (refused is { } stop)
        {
            _store.SaveHistory(notify: false);
            Refused(stop.Item1, stop.Item2);
            return;
        }
        _entry.Undone = true;
        _store.SaveHistory();
    }

    private void Refused(HistoryOutput output, TrashRefusal refusal)
    {
        UndoError = _loc.Format("home.undo_failed", Path.GetFileName(output.Path), _loc[refusal.ReasonKey]);
        CanUndo = UndoLeft();
    }

    [RelayCommand]
    private void RemoveFromHistory() => _store?.RemoveHistory(_entry);

    [RelayCommand]
    private void OpenFolder()
    {
        if (_output is not null && ConversionService.Exists(_output))
            _platform.RevealInFileManager(_output);
    }

    [RelayCommand]
    private void OpenFile()
    {
        if (CanOpen && ConversionService.Exists(_output!))
            _platform.OpenFile(_output!);
    }

    [RelayCommand]
    private void OpenWith()
    {
        if (CanOpenWith && File.Exists(_output))
            _platform.OpenWith(_output!);
    }
}

public sealed partial class HomePageViewModel : ObservableObject, IDisposable, ISearchablePage, INavigablePage
{
    private readonly UserDataStore _store;
    private readonly ILocalizer _loc;
    private readonly IPlatformServices _platform;
    private readonly Services.Triggers.TriggerService? _triggers;
    private readonly ConversionService? _conversions;
    private readonly ElevationService? _elevation;
    private readonly StagedFiles _staged;
    private Action<string>? _navigate;

    public HomePageViewModel(UserDataStore store, ILocalizer loc, IPlatformServices platform, StagedFiles staged,
        Services.Triggers.TriggerService? triggers = null,
        ConversionService? conversions = null, ElevationService? elevation = null)
    {
        _store = store;
        _loc = loc;
        _platform = platform;
        _staged = staged;
        _triggers = triggers;
        _conversions = conversions;
        _elevation = elevation;
        if (triggers is not null)
            triggers.StatusChanged += OnTriggerStatusChanged;
        if (elevation is not null)
            elevation.PropertyChanged += OnElevationChanged;
        var drag = store.Settings.Triggers.FirstOrDefault(t => t.Enabled && t.Kind == TriggerKind.Drag);
        DropHint = loc.Format(OperatingSystem.IsMacOS() ? "home.drop_hint_macos" : OperatingSystem.IsLinux() ? "home.drop_hint_linux" : "home.drop_hint", drag is null ? "—" : GestureText.Modifiers(drag.Modifiers));
        store.HistoryChanged += OnHistoryChanged;
        Queue.CollectionChanged += OnQueueChanged;
        _staged.PropertyChanged += OnStagedChanged;
        Reload();
    }

    public void AttachNavigation(Action<string> navigate) => _navigate = navigate;

    private void NavigateTo(string key) => _navigate?.Invoke(key);

    [RelayCommand]
    private void StartConversion() => NavigateTo("convert");

    [RelayCommand]
    private void QuickConvert() => NavigateTo("convert");

    [RelayCommand]
    private void QuickCompress() => NavigateTo("compress");

    [RelayCommand]
    private void QuickMergePdf() => NavigateTo("pdf");

    [RelayCommand]
    private void QuickDuplicates() => NavigateTo("organize");

    [RelayCommand]
    private void QuickHistory() => NavigateTo("history");

    [ObservableProperty] private int _totalConversions;
    [ObservableProperty] private int _filesProcessed;
    [ObservableProperty] private string _storageSavedText = "0 B";
    [ObservableProperty] private int _failedConversions;

    private void RefreshStats()
    {
        var stats = DashboardStats.FromHistory(_store.History);
        TotalConversions = stats.TotalConversions;
        FilesProcessed = stats.FilesProcessed;
        StorageSavedText = DashboardStats.FormatBytes(stats.StorageSavedBytes);
        FailedConversions = stats.FailedConversions;
    }

    private void OnQueueChanged(object? sender, NotifyCollectionChangedEventArgs e) => OnPropertyChanged(nameof(HasQueue));

    private void OnStagedChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(StagedFiles.Error))
            return;
        OnPropertyChanged(nameof(QueueError));
        OnPropertyChanged(nameof(HasQueueError));
    }

    private void OnHistoryChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(Reload);

    public void Dispose()
    {
        _thumbnails?.Cancel();
        _store.HistoryChanged -= OnHistoryChanged;
        Queue.CollectionChanged -= OnQueueChanged;
        _staged.PropertyChanged -= OnStagedChanged;
        if (_triggers is not null)
            _triggers.StatusChanged -= OnTriggerStatusChanged;
        if (_elevation is not null)
            _elevation.PropertyChanged -= OnElevationChanged;
    }

    private void OnTriggerStatusChanged(object? sender, EventArgs e) => OnPropertyChanged(nameof(NeedsAccessibility));

    private void OnElevationChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) =>
        OnPropertyChanged(nameof(ElevationRestartFailed));

    public bool IsElevated => _elevation?.ShellCannotReachFilee == true;
    public bool ElevationRestartFailed => _elevation?.RestartFailed == true;

    [RelayCommand]
    private void RestartWithoutAdministratorRights() => _elevation?.RestartWithoutAdministratorRights();

    public bool NeedsAccessibility => _triggers?.NeedsPermission == true;

    [RelayCommand]
    private void OpenAccessibility()
    {
        if (OperatingSystem.IsMacOS() && _platform is Filee.Platform.MacOS.MacOSPlatformServices mac)
            mac.OpenAccessibilitySettings();
    }

    public string DropHint { get; }

    public ObservableCollection<StagedFileViewModel> Queue => _staged.Cards;
    public bool HasQueue => Queue.Count > 0;
    public string QueueError => _staged.Error;
    public bool HasQueueError => QueueError.Length > 0;
    public IReadOnlyList<string> QueuedPaths => _staged.Paths;

    public void AddToQueue(IEnumerable<string> paths) => _staged.Add(paths);
    public void MoveQueued(int from, int to) => _staged.Move(from, to);
    internal void RemoveFromQueue(StagedFileViewModel card) => _staged.Remove(card);

    public void SelectQueued(int index)
    {
        for (var i = 0; i < Queue.Count; i++)
            Queue[i].IsSelected = i == index;
    }

    [RelayCommand]
    private void SelectLeft() => SelectNeighbour(CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft ? 1 : -1);

    [RelayCommand]
    private void SelectRight() => SelectNeighbour(CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft ? -1 : 1);

    [RelayCommand]
    private void DeleteSelected() => RemoveSelectedQueued();

    public void SelectNeighbour(int delta)
    {
        if (Queue.Count == 0)
            return;
        var index = Queue.ToList().FindIndex(card => card.IsSelected);
        SelectQueued(Math.Clamp(index < 0 ? 0 : index + delta, 0, Queue.Count - 1));
    }

    public void MoveSelectedQueued(int delta)
    {
        var index = Queue.ToList().FindIndex(card => card.IsSelected);
        if (index < 0 || index + delta < 0 || index + delta >= Queue.Count)
            return;
        MoveQueued(index, index + delta);
    }

    public void RemoveSelectedQueued()
    {
        var index = Queue.ToList().FindIndex(card => card.IsSelected);
        if (index < 0)
            return;
        RemoveFromQueue(Queue[index]);
        if (Queue.Count > 0)
            SelectQueued(Math.Min(index, Queue.Count - 1));
    }

    public void MarkSentToDonut() => _staged.MarkSent([.. Queue]);
    internal void ConversionStarted(ConversionJob job) => _staged.ConversionStarted(job);

    [RelayCommand]
    public void ClearQueue() => _staged.Clear();

    [RelayCommand]
    private void DismissQueueError() => _staged.Error = "";

    internal const int Shown = 12;

    public ObservableCollection<HistoryItemViewModel> History { get; } = [];

    [ObservableProperty] private string _search = "";

    partial void OnSearchChanged(string value) => Reload();

    [ObservableProperty] private bool _isEmpty;
    [ObservableProperty] private bool _noMatches;

    private void Reload()
    {
        RefreshStats();
        var query = Search.Trim();
        var entries = _store.History
            .Where(entry => query.Length == 0 || Matches(entry, query, _loc))
            .Take(Shown)
            .ToList();
        History.Clear();
        foreach (var entry in entries)
            History.Add(new HistoryItemViewModel(entry, _loc, _platform, _conversions, _store));
        IsEmpty = _store.History.Count == 0;
        NoMatches = !IsEmpty && History.Count == 0;
        LoadThumbnails();
    }

    private CancellationTokenSource? _thumbnails;
    internal Task ThumbnailsLoaded { get; private set; } = Task.CompletedTask;

    private void LoadThumbnails()
    {
        _thumbnails?.Cancel();
        var items = History.Where(item => item.ThumbnailSource is not null).ToList();
        foreach (var item in items)
            item.Thumbnail = HistoryThumbnails.Cached(item.ThumbnailSource!);
        if (items.Count == 0)
        {
            ThumbnailsLoaded = Task.CompletedTask;
            return;
        }

        var cancel = _thumbnails = new CancellationTokenSource();
        var token = cancel.Token;
        ThumbnailsLoaded = Task.Run(() =>
        {
            foreach (var item in items)
            {
                if (token.IsCancellationRequested)
                    return;
                var bitmap = HistoryThumbnails.Load(item.ThumbnailSource!);
                Dispatcher.UIThread.Post(() =>
                {
                    if (!token.IsCancellationRequested)
                        item.Thumbnail = bitmap;
                });
            }
        }, token);
    }

    private static bool Matches(HistoryEntry entry, string query, ILocalizer loc)
    {
        return Contains(HistoryItemViewModel.NameOf(entry, loc))
               || Contains(entry.PresetName)
               || Contains(entry.SourceFormat)
               || Contains(entry.TargetFormat)
               || entry.Sources.Any(source => Contains(Path.GetFileName(source)));

        bool Contains(string? text) => text?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true;
    }

    [RelayCommand]
    private void ClearHistory()
    {
        Search = "";
        _store.ClearHistory();
        Reload();
    }
}
