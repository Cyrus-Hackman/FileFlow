// Smart Compression workspace: select multiple images, PDFs, videos, or audio files, configure quality,
// preview supported images, get real size estimates via CompressionEstimator, and view actual compression results.

using System.Collections.ObjectModel;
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
using Filee.Core.Presets;
using Filee.Core.Settings;
using Filee.Engines;
using Filee.Engines.Media;

namespace Filee.App.ViewModels.Pages;

public sealed partial class CompressFileItem : ObservableObject
{
    private readonly ILocalizer _loc;

    public CompressFileItem(string path, CompressionKind? kind, long originalBytes, ILocalizer loc)
    {
        Path = path;
        Name = System.IO.Path.GetFileName(path);
        Kind = kind;
        OriginalBytes = originalBytes;
        OriginalSizeText = DashboardStats.FormatBytes(originalBytes);
        Extension = System.IO.Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
        IsImage = FormatRegistry.Detect(path)?.Category == FormatCategory.Image;
        _loc = loc;
        StatusText = kind is null ? loc["compress.unsupported_kind"] : loc["compress.ready"];
    }

    public string Path { get; }
    public string Name { get; }
    public string Extension { get; }
    public CompressionKind? Kind { get; }
    public bool IsImage { get; }
    public long OriginalBytes { get; }
    public string OriginalSizeText { get; }

    [ObservableProperty] private string _statusText;
    [ObservableProperty] private string _compressedSizeText = "—";
    [ObservableProperty] private string _reductionText = "—";
    [ObservableProperty] private string _outputPath = "";
    [ObservableProperty] private string? _errorText;
    [ObservableProperty] private bool _hasError;
    [ObservableProperty] private bool _isSucceeded;

    public void UpdateFromResult(FileResult result)
    {
        if (result.State == FileState.Done)
        {
            var output = result.Outputs.FirstOrDefault();
            long outBytes = result.OutputBytes;
            if (outBytes <= 0 && output is not null && File.Exists(output))
            {
                try { outBytes = new FileInfo(output).Length; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            if (output is not null && File.Exists(output))
            {
                OutputPath = output;
                CompressedSizeText = DashboardStats.FormatBytes(outBytes);
                var pct = OriginalBytes > 0 && outBytes < OriginalBytes
                    ? Math.Round((OriginalBytes - outBytes) * 100.0 / OriginalBytes, 1)
                    : 0;
                ReductionText = pct > 0 ? $"-{pct:0.#}%" : "0%";
                IsSucceeded = true;
                HasError = false;
                ErrorText = null;
                StatusText = result.NoticeKey == "notice.pdf_not_smaller"
                    ? _loc["compress.kept_not_smaller"]
                    : _loc["toast.done"];
                return;
            }
        }

        if (result.State == FileState.Failed)
        {
            IsSucceeded = false;
            HasError = true;
            ErrorText = FailureText.Reason(_loc, result.ErrorKey, result.ErrorDetail);
            StatusText = _loc["toast.failed"];
            CompressedSizeText = "—";
            ReductionText = "—";
            return;
        }

        if (result.State == FileState.Cancelled)
        {
            IsSucceeded = false;
            HasError = false;
            StatusText = _loc["toast.cancelled"];
            return;
        }

        if (result.State == FileState.Skipped)
        {
            IsSucceeded = false;
            StatusText = _loc["toast.skipped"];
        }
    }
}

public sealed partial class CompressPageViewModel : ObservableObject, IDisposable
{
    private readonly ConversionService _conversions;
    private readonly JobQueue _queue;
    private readonly UserDataStore _store;
    private readonly ILocalizer _loc;
    private readonly IPlatformServices _platform;
    private readonly HashSet<string> _trackedJobIds = new(StringComparer.Ordinal);
    private CompressionEstimator? _estimator;
    private CancellationTokenSource? _readEstimatorCts;
    private CancellationTokenSource? _estimateCts;
    private CancellationTokenSource? _previewCts;
    private bool _disposed;

    public CompressPageViewModel(
        ConversionService conversions,
        JobQueue queue,
        UserDataStore store,
        ILocalizer loc,
        IPlatformServices platform)
    {
        _conversions = conversions;
        _queue = queue;
        _store = store;
        _loc = loc;
        _platform = platform;

        ImageTargets =
        [
            new Choice<string>(BuiltInData.SameAsSource, loc["presets.same_as_source"]),
            new Choice<string>("webp", "WEBP"),
            new Choice<string>("jpg", "JPG"),
            new Choice<string>("avif", "AVIF"),
            new Choice<string>("jxl", "JPEG XL"),
        ];
        _selectedImageTarget = ImageTargets[0];

        VideoQualities = Enum.GetValues<MediaQuality>()
            .Select(v => new Choice<MediaQuality>(v, loc[$"presets.media_quality.{v}"]))
            .ToList();
        _selectedVideoQuality = VideoQualities.FirstOrDefault(v => v.Value == MediaQuality.Balanced) ?? VideoQualities[0];

        AudioBitrates =
        [
            .. PresetEditorViewModel.BitrateSteps.Select(k => new Choice<int>(k, k == 0 ? loc["presets.audio_bitrate.auto"] : $"{k} kbps")),
        ];
        _selectedAudioBitrate = AudioBitrates.FirstOrDefault(b => b.Value == 128) ?? AudioBitrates[0];

        PdfLevels = Enum.GetValues<PdfCompression>()
            .Where(v => v != PdfCompression.None)
            .Select(v => new Choice<PdfCompression>(v, loc[$"presets.pdf_compression.{v}"]))
            .ToList();
        _selectedPdfLevel = PdfLevels.FirstOrDefault(l => l.Value == PdfCompression.Ebook) ?? PdfLevels[0];

        OutputLocations =
        [
            new Choice<OutputLocation>(OutputLocation.SameFolder, loc[$"presets.location.{OutputLocation.SameFolder}"]),
            new Choice<OutputLocation>(OutputLocation.Subfolder, loc[$"presets.location.{OutputLocation.Subfolder}"]),
            new Choice<OutputLocation>(OutputLocation.CustomFolder, loc[$"presets.location.{OutputLocation.CustomFolder}"]),
        ];
        var def = store.Settings.DefaultOutput;
        var initialLoc = def.Location == OutputLocation.Default ? OutputLocation.SameFolder : def.Location;
        _selectedLocation = OutputLocations.FirstOrDefault(l => l.Value == initialLoc) ?? OutputLocations[0];
        _subfolderName = string.IsNullOrWhiteSpace(def.SubfolderName) ? "compressed" : def.SubfolderName;
        _customFolder = def.CustomFolder;
        _preserveOriginalFiles = store.Settings.PreserveOriginalFiles;
        _onlyIfSmaller = true;
        _isFfmpegAvailable = FfmpegConverter.Locate() is not null;

        _queue.JobFinished += OnJobFinished;
    }

    public string Title => _loc["compress.title"];
    public string Subtitle => _loc["compress.subtitle"];

    public ObservableCollection<CompressFileItem> Files { get; } = [];
    public bool HasFiles => Files.Count > 0;
    public bool HasNoFiles => Files.Count == 0;

    [ObservableProperty] private CompressFileItem? _selectedFile;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreviewImage))]
    private Bitmap? _previewImage;

    public bool HasPreviewImage => PreviewImage is not null;

    [ObservableProperty] private bool _showImageControls;
    [ObservableProperty] private bool _showPdfControls;
    [ObservableProperty] private bool _showVideoControls;
    [ObservableProperty] private bool _showAudioControls;
    [ObservableProperty] private bool _isFfmpegAvailable;
    public bool NeedsFfmpegNotice => (ShowVideoControls || ShowAudioControls) && !IsFfmpegAvailable;

    [ObservableProperty] private int _imageQuality = 75;
    public IReadOnlyList<Choice<string>> ImageTargets { get; }
    [ObservableProperty] private Choice<string> _selectedImageTarget;

    public IReadOnlyList<Choice<MediaQuality>> VideoQualities { get; }
    [ObservableProperty] private Choice<MediaQuality> _selectedVideoQuality;

    public IReadOnlyList<Choice<int>> AudioBitrates { get; }
    [ObservableProperty] private Choice<int> _selectedAudioBitrate;

    public IReadOnlyList<Choice<PdfCompression>> PdfLevels { get; }
    [ObservableProperty] private Choice<PdfCompression> _selectedPdfLevel;

    public IReadOnlyList<Choice<OutputLocation>> OutputLocations { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSubfolder), nameof(ShowCustomFolder))]
    private Choice<OutputLocation> _selectedLocation;

    public bool ShowSubfolder => SelectedLocation.Value == OutputLocation.Subfolder;
    public bool ShowCustomFolder => SelectedLocation.Value == OutputLocation.CustomFolder;

    [ObservableProperty] private string _subfolderName;
    [ObservableProperty] private string _customFolder;
    [ObservableProperty] private bool _preserveOriginalFiles;
    [ObservableProperty] private bool _onlyIfSmaller;

    [ObservableProperty] private string _originalTotalText = "0 B";
    [ObservableProperty] private string _estimateText = "—";
    [ObservableProperty] private string _actualResultText = "";
    [ObservableProperty] private bool _hasActualResult;
    [ObservableProperty] private bool _isCompressing;
    [ObservableProperty] private string _errorBanner = "";
    public bool HasErrorBanner => !string.IsNullOrWhiteSpace(ErrorBanner);

    public bool CanCompress => Files.Any(f => f.Kind is not null) && !IsCompressing;

    partial void OnErrorBannerChanged(string value) => OnPropertyChanged(nameof(HasErrorBanner));
    partial void OnIsCompressingChanged(bool value) => OnPropertyChanged(nameof(CanCompress));

    partial void OnImageQualityChanged(int value) => _ = EstimateDelayedAsync();

    partial void OnSelectedImageTargetChanged(Choice<string>? oldValue, Choice<string> newValue)
    {
        if (!Choices.Restore(oldValue, newValue, v => SelectedImageTarget = v))
            RefreshKindsAndEstimator();
    }

    partial void OnSelectedVideoQualityChanged(Choice<MediaQuality>? oldValue, Choice<MediaQuality> newValue)
    {
        if (!Choices.Restore(oldValue, newValue, v => SelectedVideoQuality = v))
            _ = EstimateNowAsync();
    }

    partial void OnSelectedAudioBitrateChanged(Choice<int>? oldValue, Choice<int> newValue)
    {
        if (!Choices.Restore(oldValue, newValue, v => SelectedAudioBitrate = v))
            _ = EstimateNowAsync();
    }

    partial void OnSelectedPdfLevelChanged(Choice<PdfCompression>? oldValue, Choice<PdfCompression> newValue)
    {
        if (!Choices.Restore(oldValue, newValue, v => SelectedPdfLevel = v))
            _ = EstimateNowAsync();
    }

    partial void OnSelectedFileChanged(CompressFileItem? value) => _ = LoadPreviewAsync(value);

    public void AddFiles(IEnumerable<string> paths)
    {
        ErrorBanner = "";
        HasActualResult = false;
        ActualResultText = "";
        var existing = Files.Select(f => f.Path).ToHashSet(FileSystemPaths.Comparer);
        var added = false;
        var probePreset = BuildBaseImageProbePreset();

        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path) || !existing.Add(path))
                continue;
            long size = 0;
            try { size = new FileInfo(path).Length; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }

            var kind = DetectCompressionKind(probePreset, path);
            Files.Add(new CompressFileItem(path, kind, size, _loc));
            added = true;
        }

        if (added)
        {
            SelectedFile ??= Files.FirstOrDefault(f => f.IsImage) ?? Files.FirstOrDefault();
            RefreshKindsAndEstimator();
        }
    }

    [RelayCommand]
    private void RemoveFile(CompressFileItem? item)
    {
        if (item is null || IsCompressing)
            return;
        Files.Remove(item);
        if (ReferenceEquals(SelectedFile, item))
            SelectedFile = Files.FirstOrDefault(f => f.IsImage) ?? Files.FirstOrDefault();
        RefreshKindsAndEstimator();
    }

    [RelayCommand]
    private void ClearFiles()
    {
        if (IsCompressing)
            return;
        Files.Clear();
        SelectedFile = null;
        HasActualResult = false;
        ActualResultText = "";
        ErrorBanner = "";
        RefreshKindsAndEstimator();
    }

    [RelayCommand]
    private void Compress()
    {
        ErrorBanner = "";
        if (!CanCompress)
            return;
        if (ShowCustomFolder && string.IsNullOrWhiteSpace(CustomFolder))
        {
            ErrorBanner = _loc["convert.choose_folder_error"];
            return;
        }

        var compressible = Files.Where(f => f.Kind is not null).ToList();
        if (compressible.Count == 0)
            return;

        IsCompressing = true;
        HasActualResult = false;
        ActualResultText = "";
        _trackedJobIds.Clear();

        var choice = CurrentChoice();
        var byCategory = compressible.GroupBy(f => f.Kind!.Value);

        foreach (var group in byCategory)
        {
            var preset = BuildPresetForKind(group.Key, choice);
            var jobVm = _conversions.Start(group.Select(g => g.Path).ToList(), preset);
            if (jobVm is not null)
            {
                _trackedJobIds.Add(jobVm.Job.Id);
                foreach (var item in group)
                    item.StatusText = _loc["queue.status.running"];
            }
        }

        if (_trackedJobIds.Count == 0)
        {
            IsCompressing = false;
            ErrorBanner = _loc["error.no_route"];
        }
    }

    private void OnJobFinished(object? sender, ConversionJob job)
    {
        if (!_trackedJobIds.Contains(job.Id))
            return;

        Dispatcher.UIThread.Post(() =>
        {
            foreach (var fileResult in job.Files)
            {
                var item = Files.FirstOrDefault(f => FileSystemPaths.Comparer.Equals(f.Path, fileResult.SourcePath));
                item?.UpdateFromResult(fileResult);
            }

            _trackedJobIds.Remove(job.Id);
            if (_trackedJobIds.Count == 0)
            {
                IsCompressing = false;
                UpdateActualSummary();
            }
        });
    }

    private void UpdateActualSummary()
    {
        var succeeded = Files.Where(f => f.IsSucceeded).ToList();
        var failedCount = Files.Count(f => f.HasError);
        if (succeeded.Count == 0)
        {
            ActualResultText = failedCount > 0 ? _loc.Format("compress.summary_failed", failedCount) : "";
            HasActualResult = !string.IsNullOrEmpty(ActualResultText);
            return;
        }

        long orig = 0, comp = 0;
        foreach (var item in succeeded)
        {
            orig += item.OriginalBytes;
            if (!string.IsNullOrEmpty(item.OutputPath) && File.Exists(item.OutputPath))
            {
                try { comp += new FileInfo(item.OutputPath).Length; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        var saved = Math.Max(0, orig - comp);
        var pct = orig > 0 && saved > 0 ? Math.Round(saved * 100.0 / orig, 1) : 0;
        ActualResultText = _loc.Format("compress.summary_actual",
            succeeded.Count,
            DashboardStats.FormatBytes(orig),
            DashboardStats.FormatBytes(comp),
            $"{pct:0.#}%");
        HasActualResult = true;
    }

    private CompressionChoice CurrentChoice() =>
        new(ImageQuality, SelectedVideoQuality.Value, SelectedAudioBitrate.Value, SelectedPdfLevel.Value);

    private Preset BuildBaseImageProbePreset() => new()
    {
        TargetFormat = SelectedImageTarget.Value,
        AskCompression = true,
        Image = new ImageOptions { Quality = ImageQuality },
        Pdf = new PdfOptions { Compression = SelectedPdfLevel.Value },
        Media = new MediaOptions { Quality = SelectedVideoQuality.Value, AudioBitrateKbps = SelectedAudioBitrate.Value },
    };

    private Preset BuildPresetForKind(CompressionKind kind, CompressionChoice choice)
    {
        var preset = new Preset
        {
            Name = _loc["compress.title"],
            TargetFormat = kind == CompressionKind.Image ? SelectedImageTarget.Value : BuiltInData.SameAsSource,
            Image = new ImageOptions { Quality = choice.ImageQuality },
            Pdf = new PdfOptions { Compression = choice.Pdf },
            Media = new MediaOptions { Quality = choice.VideoQuality, AudioBitrateKbps = choice.AudioBitrateKbps },
            Output = new OutputRule
            {
                Location = SelectedLocation.Value,
                SubfolderName = string.IsNullOrWhiteSpace(SubfolderName) ? "compressed" : SubfolderName.Trim(),
                CustomFolder = CustomFolder.Trim(),
                ReplaceOriginal = !PreserveOriginalFiles,
                OnlyIfSmaller = OnlyIfSmaller,
                KeepDates = _store.Settings.KeepFileDates,
            },
        };
        return preset;
    }

    private static CompressionKind? DetectCompressionKind(Preset imageProbe, string path)
    {
        if (FormatRegistry.Detect(path) is not { } fmt)
            return null;
        return fmt.Category switch
        {
            FormatCategory.Image => CompressionKind.Image,
            FormatCategory.Pdf => CompressionKind.Pdf,
            FormatCategory.Video => CompressionKind.Video,
            FormatCategory.Audio => CompressionKind.Audio,
            _ => AskedCompression.KindOf(imageProbe, path),
        };
    }

    private void RefreshKindsAndEstimator()
    {
        OnPropertyChanged(nameof(HasFiles));
        OnPropertyChanged(nameof(HasNoFiles));
        OnPropertyChanged(nameof(CanCompress));

        var kinds = Files.Select(f => f.Kind).OfType<CompressionKind>().ToHashSet();
        ShowImageControls = kinds.Contains(CompressionKind.Image);
        ShowPdfControls = kinds.Contains(CompressionKind.Pdf);
        ShowVideoControls = kinds.Contains(CompressionKind.Video);
        ShowAudioControls = kinds.Contains(CompressionKind.Audio);
        OnPropertyChanged(nameof(NeedsFfmpegNotice));

        var totalBytes = Files.Sum(f => f.OriginalBytes);
        OriginalTotalText = DashboardStats.FormatBytes(totalBytes);

        _ = ReloadEstimatorAsync();
    }

    private async Task ReloadEstimatorAsync()
    {
        _readEstimatorCts?.Cancel();
        _readEstimatorCts?.Dispose();
        _estimator?.Dispose();
        _estimator = null;

        if (Files.Count == 0)
        {
            EstimateText = "—";
            return;
        }

        var cts = _readEstimatorCts = new CancellationTokenSource();
        var probe = BuildBaseImageProbePreset();
        var estimatable = Files
            .Where(f => AskedCompression.KindOf(probe, f.Path) is not null)
            .Select(f => f.Path)
            .ToList();

        if (estimatable.Count == 0)
        {
            EstimateText = _loc["compress.estimate_unavailable"];
            return;
        }

        EstimateText = _loc["compression.estimating"];
        try
        {
            var estimator = await CompressionEstimator.ReadAsync(estimatable, probe, cancellationToken: cts.Token);
            if (cts.IsCancellationRequested)
            {
                estimator.Dispose();
                return;
            }
            _estimator = estimator;
            await EstimateNowAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (!cts.IsCancellationRequested)
                EstimateText = _loc["compress.estimate_unavailable"];
        }
    }

    private async Task EstimateDelayedAsync()
    {
        _estimateCts?.Cancel();
        _estimateCts?.Dispose();
        var cts = _estimateCts = new CancellationTokenSource();
        try
        {
            await Task.Delay(250, cts.Token);
            await EstimateCoreAsync(cts.Token);
        }
        catch (OperationCanceledException) { }
    }

    private async Task EstimateNowAsync()
    {
        _estimateCts?.Cancel();
        _estimateCts?.Dispose();
        var cts = _estimateCts = new CancellationTokenSource();
        try
        {
            await EstimateCoreAsync(cts.Token);
        }
        catch (OperationCanceledException) { }
    }

    private async Task EstimateCoreAsync(CancellationToken ct)
    {
        if (_estimator is null)
            return;
        EstimateText = _loc["compression.estimating"];
        var bytes = await _estimator.EstimateAsync(CurrentChoice(), ct);
        if (ct.IsCancellationRequested)
            return;
        if (bytes is not { } estimated)
        {
            EstimateText = _loc["compress.estimate_unavailable"];
            return;
        }
        var src = _estimator.SourceBytes;
        var pct = AskedCompression.PercentSmaller(src, estimated);
        EstimateText = pct > 0
            ? $"{DashboardStats.FormatBytes(estimated)} (-{pct}%)"
            : DashboardStats.FormatBytes(estimated);
    }

    private async Task LoadPreviewAsync(CompressFileItem? item)
    {
        _previewCts?.Cancel();
        _previewCts?.Dispose();
        var prev = PreviewImage;
        PreviewImage = null;
        prev?.Dispose();

        if (item is null || !item.IsImage || !File.Exists(item.Path))
            return;

        var cts = _previewCts = new CancellationTokenSource();
        var bitmap = await Task.Run(() =>
        {
            try
            {
                using var stream = new FileStream(item.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return Bitmap.DecodeToWidth(stream, 420);
            }
            catch
            {
                return null;
            }
        }, cts.Token);

        if (cts.IsCancellationRequested)
        {
            bitmap?.Dispose();
            return;
        }
        PreviewImage = bitmap;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _queue.JobFinished -= OnJobFinished;
        _readEstimatorCts?.Cancel();
        _readEstimatorCts?.Dispose();
        _estimateCts?.Cancel();
        _estimateCts?.Dispose();
        _previewCts?.Cancel();
        _previewCts?.Dispose();
        _estimator?.Dispose();
        PreviewImage?.Dispose();
    }
}
