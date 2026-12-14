// Advanced Conversion Queue: stage multiple files, choose format/preset and destination, monitor per-file and
// overall progress, ETA, pause/resume, cancel individual jobs/files, retry failed items, and remove completed jobs.

using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Filee.App.Services;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.History;
using Filee.Core.Localization;
using Filee.Core.Platform;
using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.App.ViewModels.Pages;

public sealed class StagedInputItem(string path, string name, string formatBadge, string sizeText)
{
    public string Path { get; } = path;
    public string Name { get; } = name;
    public string FormatBadge { get; } = formatBadge;
    public string SizeText { get; } = sizeText;
}

public sealed partial class ConvertPageViewModel : ObservableObject, IDisposable, ISearchablePage
{
    private readonly ConversionService _conversions;
    private readonly ConverterCatalog _catalog;
    private readonly UserDataStore _store;
    private readonly ILocalizer _loc;
    private readonly IPlatformServices _platform;
    private readonly DispatcherTimer _etaTimer;
    private bool _disposed;

    public ConvertPageViewModel(
        ConversionService conversions,
        ConverterCatalog catalog,
        UserDataStore store,
        ILocalizer loc,
        IPlatformServices platform)
    {
        _conversions = conversions;
        _catalog = catalog;
        _store = store;
        _loc = loc;
        _platform = platform;

        OutputLocations =
        [
            new Choice<OutputLocation>(OutputLocation.SameFolder, loc[$"presets.location.{OutputLocation.SameFolder}"]),
            new Choice<OutputLocation>(OutputLocation.Subfolder, loc[$"presets.location.{OutputLocation.Subfolder}"]),
            new Choice<OutputLocation>(OutputLocation.CustomFolder, loc[$"presets.location.{OutputLocation.CustomFolder}"]),
        ];
        var def = store.Settings.DefaultOutput;
        var initialLoc = def.Location == OutputLocation.Default ? OutputLocation.SameFolder : def.Location;
        _selectedLocation = OutputLocations.FirstOrDefault(l => l.Value == initialLoc) ?? OutputLocations[0];
        _subfolderName = string.IsNullOrWhiteSpace(def.SubfolderName) ? "converted" : def.SubfolderName;
        _customFolder = def.CustomFolder;
        _preserveOriginalFiles = store.Settings.PreserveOriginalFiles;

        Presets = store.Presets
            .Where(p => !p.IsGroup && !p.IsTool)
            .Select(p => new Choice<string>(p.Id, loc.DisplayName(p), FormatLabels.NameOf(loc, p.TargetFormat)))
            .ToList();
        _selectedPreset = Presets.FirstOrDefault();

        RefreshTargetFormats();

        _etaTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => RefreshQueueSummary());
        _conversions.QueueJobs.CollectionChanged += OnQueueJobsChanged;
        _catalog.Changed += OnCatalogChanged;
        RebuildVisibleJobs();
        RefreshQueueSummary();
    }

    public string Title => _loc["convert.title"];
    public string Subtitle => _loc["convert.subtitle"];

    public ObservableCollection<StagedInputItem> StagedInputs { get; } = [];
    public bool HasStagedInputs => StagedInputs.Count > 0;
    public bool CanStartConversion => StagedInputs.Count > 0 && (UsePreset ? SelectedPreset is not null : SelectedTargetFormat is not null);

    public ObservableCollection<Choice<string>> TargetFormats { get; } = [];
    public IReadOnlyList<Choice<string>> Presets { get; }
    public IReadOnlyList<Choice<OutputLocation>> OutputLocations { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartConversion), nameof(UseFormatMode))]
    private bool _usePreset;

    public bool UseFormatMode => !UsePreset;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartConversion))]
    private Choice<string>? _selectedTargetFormat;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartConversion))]
    private Choice<string>? _selectedPreset;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSubfolder), nameof(ShowCustomFolder))]
    private Choice<OutputLocation> _selectedLocation;

    public bool ShowSubfolder => SelectedLocation.Value == OutputLocation.Subfolder;
    public bool ShowCustomFolder => SelectedLocation.Value == OutputLocation.CustomFolder;

    [ObservableProperty] private string _subfolderName;
    [ObservableProperty] private string _customFolder;
    [ObservableProperty] private bool _preserveOriginalFiles;
    [ObservableProperty] private string _validationMessage = "";
    public bool HasValidationMessage => !string.IsNullOrWhiteSpace(ValidationMessage);

    partial void OnValidationMessageChanged(string value) => OnPropertyChanged(nameof(HasValidationMessage));

    public ObservableCollection<JobViewModel> Jobs { get; } = [];
    public bool HasJobs => Jobs.Count > 0;
    public bool HasNoJobs => Jobs.Count == 0;

    [ObservableProperty] private string _search = "";

    partial void OnSearchChanged(string value) => RebuildVisibleJobs();

    [ObservableProperty] private double _overallProgress;
    [ObservableProperty] private string _overallProgressText = "0%";
    [ObservableProperty] private string _overallEtaText = "";
    [ObservableProperty] private bool _hasOverallEta;
    [ObservableProperty] private int _runningCount;
    [ObservableProperty] private bool _hasRunningJobs;
    [ObservableProperty] private bool _hasPausedJobs;
    [ObservableProperty] private bool _hasCompletedJobs;

    public void AddFiles(IEnumerable<string> paths)
    {
        ValidationMessage = "";
        var existing = StagedInputs.Select(i => i.Path).ToHashSet(FileSystemPaths.Comparer);
        var added = false;
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path) || (!File.Exists(path) && !Directory.Exists(path)))
                continue;
            if (!existing.Add(path))
                continue;

            var isDir = Directory.Exists(path);
            var ext = isDir ? "DIR" : Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(ext))
                ext = "FILE";
            long bytes = 0;
            if (!isDir)
            {
                try { bytes = new FileInfo(path).Length; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            StagedInputs.Add(new StagedInputItem(path, Path.GetFileName(path), ext, isDir ? _loc["convert.folder_badge"] : DashboardStats.FormatBytes(bytes)));
            added = true;
        }
        if (added)
        {
            RefreshTargetFormats();
            OnPropertyChanged(nameof(HasStagedInputs));
            OnPropertyChanged(nameof(CanStartConversion));
        }
    }

    [RelayCommand]
    private void RemoveStaged(StagedInputItem? item)
    {
        if (item is null)
            return;
        StagedInputs.Remove(item);
        RefreshTargetFormats();
        OnPropertyChanged(nameof(HasStagedInputs));
        OnPropertyChanged(nameof(CanStartConversion));
    }

    [RelayCommand]
    private void ClearStaged()
    {
        StagedInputs.Clear();
        RefreshTargetFormats();
        OnPropertyChanged(nameof(HasStagedInputs));
        OnPropertyChanged(nameof(CanStartConversion));
    }

    [RelayCommand]
    private void StartConversion()
    {
        ValidationMessage = "";
        if (StagedInputs.Count == 0)
            return;

        if (ShowCustomFolder && string.IsNullOrWhiteSpace(CustomFolder))
        {
            ValidationMessage = _loc["convert.choose_folder_error"];
            return;
        }

        Preset? preset;
        if (UsePreset)
        {
            if (SelectedPreset is null || _store.FindPreset(SelectedPreset.Value) is not { } found)
                return;
            preset = found.Clone();
        }
        else
        {
            if (SelectedTargetFormat is null)
                return;
            preset = new Preset
            {
                Name = SelectedTargetFormat.Label,
                TargetFormat = SelectedTargetFormat.Value,
            };
        }

        preset.Output.Location = SelectedLocation.Value;
        if (SelectedLocation.Value == OutputLocation.Subfolder)
            preset.Output.SubfolderName = string.IsNullOrWhiteSpace(SubfolderName) ? "converted" : SubfolderName.Trim();
        else if (SelectedLocation.Value == OutputLocation.CustomFolder)
            preset.Output.CustomFolder = CustomFolder.Trim();

        preset.Output.ReplaceOriginal = !PreserveOriginalFiles;
        preset.Output.KeepDates = _store.Settings.KeepFileDates;

        var files = StagedInputs.Select(s => s.Path).ToList();
        var started = _conversions.Start(files, preset);
        if (started is null)
        {
            ValidationMessage = _loc["error.no_route"];
            return;
        }

        StagedInputs.Clear();
        RefreshTargetFormats();
        OnPropertyChanged(nameof(HasStagedInputs));
        OnPropertyChanged(nameof(CanStartConversion));
        RefreshQueueSummary();
    }

    [RelayCommand]
    private void PauseAll()
    {
        _conversions.PauseAll();
        RefreshQueueSummary();
    }

    [RelayCommand]
    private void ResumeAll()
    {
        _conversions.ResumeAll();
        RefreshQueueSummary();
    }

    [RelayCommand]
    private void ClearCompleted()
    {
        _conversions.ClearCompletedQueue();
        RebuildVisibleJobs();
        RefreshQueueSummary();
    }

    [RelayCommand]
    private void RemoveJob(JobViewModel? job)
    {
        if (job is null || job.IsRunning)
            return;
        _conversions.RemoveFromQueue(job);
        RebuildVisibleJobs();
        RefreshQueueSummary();
    }

    private void RefreshTargetFormats()
    {
        var previous = SelectedTargetFormat?.Value;
        var planner = _catalog.CreatePlanner();
        var sourceIds = StagedInputs
            .Select(i => Directory.Exists(i.Path) ? FormatRegistry.Folder : FormatRegistry.Detect(i.Path)?.Id)
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var writable = FormatRegistry.Known.Where(f => f.Writable).ToList();
        var compatible = sourceIds.Count == 0
            ? writable
            : writable.Where(target => sourceIds.Any(src => planner.CanConvert(src, target.Id))).ToList();

        TargetFormats.Clear();
        foreach (var fmt in compatible)
            TargetFormats.Add(new Choice<string>(fmt.Id, FormatLabels.NameOf(_loc, fmt.Id) ?? fmt.DisplayName, fmt.Category.ToString()));

        SelectedTargetFormat = (previous is not null ? TargetFormats.FirstOrDefault(f => f.Value == previous) : null)
                               ?? TargetFormats.FirstOrDefault();
    }

    private void OnCatalogChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(RefreshTargetFormats);

    private void OnQueueJobsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RebuildVisibleJobs();
        RefreshQueueSummary();
    }

    private void RebuildVisibleJobs()
    {
        var query = Search.Trim();
        Jobs.Clear();
        foreach (var job in _conversions.QueueJobs)
        {
            if (query.Length == 0 || Matches(job, query))
                Jobs.Add(job);
        }
        OnPropertyChanged(nameof(HasJobs));
        OnPropertyChanged(nameof(HasNoJobs));
    }

    private static bool Matches(JobViewModel job, string query)
    {
        if (job.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase))
            return true;
        if (job.OutputFormatText.Contains(query, StringComparison.CurrentCultureIgnoreCase))
            return true;
        return job.FileItems.Any(f => f.InputFileName.Contains(query, StringComparison.CurrentCultureIgnoreCase));
    }

    private void RefreshQueueSummary()
    {
        var all = _conversions.QueueJobs;
        var running = all.Where(j => j.IsRunning).ToList();
        RunningCount = running.Count;
        HasRunningJobs = running.Count > 0;
        HasPausedJobs = running.Any(j => j.IsPaused);
        HasCompletedJobs = all.Any(j => !j.IsRunning);

        if (running.Count > 0)
        {
            foreach (var job in running)
                job.Refresh();

            var avg = running.Average(j => j.Job.Progress) * 100;
            OverallProgress = Math.Clamp(avg, 0, 100);
            OverallProgressText = $"{OverallProgress:0}%";

            var maxRemaining = running
                .Select(j => j.Job.EstimatedRemaining())
                .Where(t => t.HasValue)
                .Select(t => t!.Value)
                .DefaultIfEmpty()
                .Max();
            if (maxRemaining > TimeSpan.Zero)
            {
                OverallEtaText = maxRemaining.TotalMinutes >= 1
                    ? _loc.Format("queue.eta_ms", (int)maxRemaining.TotalMinutes, maxRemaining.Seconds)
                    : _loc.Format("queue.eta_s", Math.Max(1, (int)Math.Ceiling(maxRemaining.TotalSeconds)));
                HasOverallEta = true;
            }
            else
            {
                OverallEtaText = "";
                HasOverallEta = false;
            }

            if (!_etaTimer.IsEnabled)
                _etaTimer.Start();
        }
        else
        {
            if (_etaTimer.IsEnabled)
                _etaTimer.Stop();
            OverallProgress = all.Count > 0 ? 100 : 0;
            OverallProgressText = all.Count > 0 ? "100%" : "0%";
            OverallEtaText = "";
            HasOverallEta = false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _etaTimer.Stop();
        _conversions.QueueJobs.CollectionChanged -= OnQueueJobsChanged;
        _catalog.Changed -= OnCatalogChanged;
    }
}
