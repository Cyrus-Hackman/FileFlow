// One running / finished conversion as shown in the toast window and Convert Queue workspace.

using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Filee.App.Services;
using Filee.Core.Conversion;
using Filee.Core.History;
using Filee.Core.Localization;
using Filee.Core.Platform;
using Filee.Core.Presets;

namespace Filee.App.ViewModels;

/// <summary>Live per-file status inside a <see cref="JobViewModel"/> for the Advanced Conversion Queue.</summary>
public sealed partial class JobFileViewModel : ObservableObject
{
    private readonly ConversionJob _job;
    private readonly FileResult _file;
    private readonly ILocalizer _loc;
    private readonly IPlatformServices _platform;

    public JobFileViewModel(ConversionJob job, FileResult file, ILocalizer loc, IPlatformServices platform)
    {
        _job = job;
        _file = file;
        _loc = loc;
        _platform = platform;
        InputFullPath = file.SourcePath;
        InputFileName = Path.GetFileName(file.SourcePath);
        OutputFormat = ResolveOutputFormat(job, file);
        Refresh();
    }

    public FileResult Model => _file;
    public string InputFullPath { get; }
    public string InputFileName { get; }
    public string OutputFormat { get; }

    [ObservableProperty] private string _outputDestination = "";
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _progressText = "0%";
    [ObservableProperty] private string _resultingSizeText = "—";
    [ObservableProperty] private string? _errorText;
    [ObservableProperty] private bool _hasError;
    [ObservableProperty] private bool _isPendingOrRunning = true;
    [ObservableProperty] private bool _isDone;
    [ObservableProperty] private bool _isCancelled;
    [ObservableProperty] private bool _canOpenOutput;

    public void Refresh()
    {
        var pct = Math.Clamp(_file.Progress * 100, 0, 100);
        Progress = pct;
        ProgressText = $"{pct:0}%";

        IsPendingOrRunning = _file.State is FileState.Pending or FileState.Running;
        IsDone = _file.State == FileState.Done;
        IsCancelled = _file.State == FileState.Cancelled;

        HasError = _file.State == FileState.Failed;
        ErrorText = HasError ? FailureText.Reason(_loc, _file.ErrorKey, _file.ErrorDetail) : null;

        var firstOutput = _file.Outputs.FirstOrDefault();
        CanOpenOutput = firstOutput is not null && ConversionService.Exists(firstOutput);

        OutputDestination = firstOutput is not null
            ? firstOutput
            : ResolvePlannedDestination(_job, _file);

        var outBytes = _file.OutputBytes;
        if (outBytes <= 0 && firstOutput is not null && File.Exists(firstOutput))
        {
            try { outBytes = new FileInfo(firstOutput).Length; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        ResultingSizeText = outBytes > 0
            ? (_file.SourceBytes > 0
                ? $"{DashboardStats.FormatBytes(_file.SourceBytes)} → {DashboardStats.FormatBytes(outBytes)}"
                : DashboardStats.FormatBytes(outBytes))
            : (_file.SourceBytes > 0 ? DashboardStats.FormatBytes(_file.SourceBytes) : "—");

        StatusText = _file.State switch
        {
            FileState.Pending when _job.IsPaused => _loc["queue.status.paused"],
            FileState.Pending => _loc["queue.status.queued"],
            FileState.Running when _job.IsPaused => _loc["queue.status.pausing"],
            FileState.Running => _loc["queue.status.running"],
            FileState.Done => _loc["toast.done"],
            FileState.Skipped => _loc["toast.skipped"],
            FileState.Failed => _loc["toast.failed"],
            FileState.Cancelled => _loc["toast.cancelled"],
            _ => _file.State.ToString(),
        };
    }

    [RelayCommand]
    private void CancelFile()
    {
        _job.CancelFile(_file);
        Refresh();
    }

    [RelayCommand]
    private void OpenOutput()
    {
        var first = _file.Outputs.FirstOrDefault();
        if (first is not null && File.Exists(first))
            _platform.OpenFile(first);
    }

    [RelayCommand]
    private void OpenOutputFolder()
    {
        var first = _file.Outputs.FirstOrDefault();
        if (first is not null && ConversionService.Exists(first))
            _platform.RevealInFileManager(first);
        else if (Directory.Exists(OutputDestination))
            _platform.RevealInFileManager(OutputDestination);
    }

    private static string ResolveOutputFormat(ConversionJob job, FileResult file)
    {
        var firstOut = file.Outputs.FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(firstOut))
            return Path.GetExtension(firstOut).TrimStart('.').ToUpperInvariant();
        var target = job.Preset.TargetFormat;
        if (target is BuiltInData.SameAsSource or BuiltInData.SameAsAudio)
            return Path.GetExtension(file.SourcePath).TrimStart('.').ToUpperInvariant();
        return target.ToUpperInvariant();
    }

    private static string ResolvePlannedDestination(ConversionJob job, FileResult file)
    {
        var sourceDir = Path.GetDirectoryName(file.SourcePath) ?? "";
        return job.Preset.Output.Location switch
        {
            OutputLocation.CustomFolder when !string.IsNullOrWhiteSpace(job.Preset.Output.CustomFolder) => job.Preset.Output.CustomFolder,
            OutputLocation.Subfolder => Path.Combine(sourceDir, string.IsNullOrWhiteSpace(job.Preset.Output.SubfolderName) ? "converted" : job.Preset.Output.SubfolderName),
            _ => sourceDir,
        };
    }
}

public sealed partial class JobViewModel : ObservableObject
{
    private readonly ILocalizer _loc;
    private readonly IPlatformServices _platform;
    private readonly Action<JobViewModel> _dismiss;
    private readonly Action<JobViewModel>? _retry;
    private int _refreshPending;

    public JobViewModel(ConversionJob job, ILocalizer loc, IPlatformServices platform, Action<JobViewModel> dismiss,
        Action<JobViewModel>? retry = null)
    {
        Job = job;
        _loc = loc;
        _platform = platform;
        _dismiss = dismiss;
        _retry = retry;
        var what = job.Sources.Count == 1 ? Path.GetFileName(job.Sources[0]) : loc.Format("home.files", job.Sources.Count);
        Title = loc.Format("toast.converting", what, job.PresetDisplayName);
        OutputFormatText = ResolveJobOutputFormat(job);
        DestinationText = ResolveJobDestination(job);
        foreach (var file in job.Files)
            FileItems.Add(new JobFileViewModel(job, file, loc, platform));
        job.PauseChanged += OnJobPauseChanged;
        Refresh();
        if (job.Fetcher is not null)
        {
            // Files from a browser are saved first: the speed and size badge, rewritten a few times a second.
            _badge = new DownloadBadge(loc);
            _badgeTimer = new DispatcherTimer(DownloadBadge.Interval, DispatcherPriority.Background, (_, _) => UpdateDownload(_badgeClock.Elapsed));
            _badgeTimer.Start();
        }
    }

    private void OnJobPauseChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(Refresh);

    private readonly DownloadBadge? _badge;
    private readonly DispatcherTimer? _badgeTimer;
    private readonly Stopwatch _badgeClock = Stopwatch.StartNew();

    /// <summary>
    /// "2.4 MB/s · 12.3 / 48.0 MB" while the job downloads (saves files from a browser). The last text stays while the
    /// badge pops out, so it doesn't go blank as it shrinks.
    /// </summary>
    [ObservableProperty] private string? _downloadText;

    /// <summary>The download badge shows; false once the files are saved and converting starts.</summary>
    [ObservableProperty] private bool _isDownloading;

    /// <summary>Rewrites the download badge for <paramref name="elapsed"/> since the job was shown.</summary>
    internal void UpdateDownload(TimeSpan elapsed)
    {
        if (_badge is null)
            return;
        var text = _badge.Update(elapsed, Job.Transfer());
        if (text is not null)
            DownloadText = text;
        IsDownloading = text is not null;
        if (Job.State is not (JobState.Queued or JobState.Running))
            _badgeTimer?.Stop();
    }

    public ConversionJob Job { get; }
    public ObservableCollection<JobFileViewModel> FileItems { get; } = [];

    public string Title { get; }
    public string OutputFormatText { get; }
    public string DestinationText { get; }

    /// <summary>The header and complete message, including details truncated or scrolled in a toast.</summary>
    public string NotificationText => string.Join(Environment.NewLine,
        new[] { Title, Status, IsDownloading ? DownloadText : null, ErrorDetails, Notices, MissingFontsText }
            .Where(text => !string.IsNullOrWhiteSpace(text)));

    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _progressText = "0%";
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private bool _isRunning = true;
    [ObservableProperty] private bool _isPaused;
    [ObservableProperty] private bool _canPause;
    [ObservableProperty] private bool _canResume;
    [ObservableProperty] private bool _isFinished;
    [ObservableProperty] private bool _hasErrors;
    [ObservableProperty] private bool _hasOutputs;
    [ObservableProperty] private string? _errorDetails;
    [ObservableProperty] private bool _canRetry;
    [ObservableProperty] private string? _etaText;
    [ObservableProperty] private bool _hasEta;
    [ObservableProperty] private string _resultingSizeText = "—";
    [ObservableProperty] private bool _isExpanded = true;

    /// <summary>Notes on files that converted (e.g. a PDF that couldn't be made smaller and was copied), one per line.</summary>
    [ObservableProperty] private string? _notices;
    [ObservableProperty] private bool _hasNotices;
    /// <summary>Absent document font families, combined across this drop.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMissingFonts), nameof(CanGetFonts))]
    private IReadOnlyList<string> _missingFonts = [];
    [ObservableProperty] private string? _missingFontsText;
    public bool HasMissingFonts => MissingFonts.Count > 0;
    public bool CanGetFonts => MissingFonts.Any(family => FontSources.Url(family) is not null);
    /// <summary>Extensions of failed files FileFlow can't read (".ncm"), for "Request this format".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRequestFormat))]
    private IReadOnlyList<string> _unknownExtensions = [];

    public bool CanRequestFormat => UnknownExtensions.Count > 0;

    /// <summary>Source files that failed.</summary>
    public IEnumerable<string> FailedSources => Job.Files.Where(f => f.State == FileState.Failed).Select(f => f.SourcePath);

    /// <summary>Marks a refresh as pending; returns false if one is already queued (coalesces UI updates).</summary>
    internal bool TryMarkPending() => Interlocked.Exchange(ref _refreshPending, 1) == 0;

    /// <summary>Copies job state into bindable properties. UI thread only.</summary>
    public void Refresh()
    {
        Interlocked.Exchange(ref _refreshPending, 0);
        var pct = Math.Clamp(Job.Progress * 100, 0, 100);
        Progress = pct;
        ProgressText = $"{pct:0}%";
        IsRunning = Job.State is JobState.Queued or JobState.Running;
        IsFinished = !IsRunning;
        IsPaused = Job.IsPaused && IsRunning;
        CanPause = IsRunning && !Job.IsPaused;
        CanResume = IsRunning && Job.IsPaused;
        HasOutputs = Job.Outputs.Any();

        foreach (var item in FileItems)
            item.Refresh();

        var totalOut = Job.Files.Sum(f => f.OutputBytes);
        var totalSrc = Job.Files.Sum(f => f.SourceBytes);
        ResultingSizeText = totalOut > 0
            ? (totalSrc > 0 ? $"{DashboardStats.FormatBytes(totalSrc)} → {DashboardStats.FormatBytes(totalOut)}" : DashboardStats.FormatBytes(totalOut))
            : (totalSrc > 0 ? DashboardStats.FormatBytes(totalSrc) : "—");

        var remaining = Job.EstimatedRemaining();
        if (remaining is { } eta)
        {
            EtaText = FormatEta(eta);
            HasEta = true;
        }
        else
        {
            EtaText = null;
            HasEta = false;
        }

        var failed = Job.Files.Where(f => f.State == FileState.Failed).ToList();
        HasErrors = failed.Count > 0;
        ErrorDetails = failed.Count == 0 ? null : string.Join(Environment.NewLine,
            failed.Select(f => $"{Path.GetFileName(f.SourcePath)} — {FailureText.Reason(_loc, f.ErrorKey, f.ErrorDetail)}"));
        CanRetry = _retry is not null && !IsRunning && failed.Count > 0
                   && (Job.Fetcher is null || failed.Any(f => File.Exists(f.SourcePath)))
                   && failed.Any(f => f.ErrorKey != "error.background_picture_changed");
        IReadOnlyList<string> unknown = IsRunning ? [] : FormatRequest.UnknownExtensions(
            failed.Where(f => f.ErrorKey == "error.unsupported_source").Select(f => f.SourcePath));
        if (!unknown.SequenceEqual(UnknownExtensions))
            UnknownExtensions = unknown;

        var noted = Job.Files.Where(f => f.State == FileState.Done && f.HasNotice).ToList();
        HasNotices = noted.Count > 0;
        Notices = noted.Count == 0 ? null : string.Join(Environment.NewLine,
            noted.Select(f => $"{Path.GetFileName(f.SourcePath)} — {_loc.Notice(f)}"));

        var missingFonts = Job.Files.SelectMany(f => f.MissingFonts)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        if (!missingFonts.SequenceEqual(MissingFonts, StringComparer.OrdinalIgnoreCase))
            MissingFonts = missingFonts;
        MissingFontsText = missingFonts.Count == 0 ? null
            : _loc.Format("toast.missing_fonts", LocalizationService.LeftToRight(string.Join(", ", missingFonts)));

        Status = Job.State switch
        {
            JobState.Completed when Job.Files.All(f => f.State == FileState.Skipped) => _loc["toast.skipped"],
            JobState.Completed => _loc["toast.done"],
            JobState.CompletedWithErrors => _loc.Format("toast.done_errors", failed.Count, Job.Files.Count),
            JobState.Failed => _loc["toast.failed"],
            JobState.Cancelled => _loc["toast.cancelled"],
            _ when IsPaused => _loc["queue.status.paused"],
            _ => $"{Progress:0}%",
        };
    }

    private string FormatEta(TimeSpan remaining)
    {
        if (remaining.TotalHours >= 1)
            return _loc.Format("queue.eta_hm", (int)remaining.TotalHours, remaining.Minutes);
        if (remaining.TotalMinutes >= 1)
            return _loc.Format("queue.eta_ms", remaining.Minutes, remaining.Seconds);
        return _loc.Format("queue.eta_s", Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds)));
    }

    private static string ResolveJobOutputFormat(ConversionJob job)
    {
        var target = job.Preset.TargetFormat;
        if (target is BuiltInData.SameAsSource or BuiltInData.SameAsAudio)
            return "SAME";
        return target.ToUpperInvariant();
    }

    private static string ResolveJobDestination(ConversionJob job)
    {
        if (job.Preset.Output.Location == OutputLocation.CustomFolder && !string.IsNullOrWhiteSpace(job.Preset.Output.CustomFolder))
            return job.Preset.Output.CustomFolder;
        if (job.Preset.Output.Location == OutputLocation.Subfolder)
            return string.IsNullOrWhiteSpace(job.Preset.Output.SubfolderName) ? "converted" : job.Preset.Output.SubfolderName;
        var first = job.Sources.FirstOrDefault();
        return first is not null ? (Path.GetDirectoryName(first) ?? "") : "";
    }

    [RelayCommand]
    private void OpenFolder()
    {
        var first = Job.Outputs.FirstOrDefault();
        if (first is not null)
            _platform.RevealInFileManager(first);
    }

    [RelayCommand]
    private void Pause() => Job.Pause();

    [RelayCommand]
    private void Resume() => Job.Resume();

    [RelayCommand]
    private void TogglePause()
    {
        if (Job.IsPaused) Job.Resume();
        else Job.Pause();
    }

    [RelayCommand]
    private void ToggleExpanded() => IsExpanded = !IsExpanded;

    [RelayCommand]
    private void Cancel() => Job.Cancel();

    [RelayCommand]
    private void Dismiss() => _dismiss(this);

    /// <summary>Converts the files that failed again (a new job in the toast in place of this one).</summary>
    [RelayCommand]
    private void Retry() => _retry?.Invoke(this);
}
