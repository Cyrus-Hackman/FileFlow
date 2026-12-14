// Dedicated PDF Tools workspace: inspect metadata, preview pages, merge PDFs, split PDFs, extract, rotate,
// reorder, remove pages, and add footer page numbers using Filee's existing PDFium + PDFsharp engine.

using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Filee.App.Services;
using Filee.Core.History;
using Filee.Core.Localization;
using Filee.Core.Platform;
using Filee.Core.Settings;
using Filee.Engines.Pdf;

namespace Filee.App.ViewModels.Pages;

public sealed class PdfDocumentEntry(string path, string fileName, string sizeText, int pageCount)
{
    public string Path { get; } = path;
    public string FileName { get; } = fileName;
    public string SizeText { get; } = sizeText;
    public int PageCount { get; } = pageCount;
    public string SummaryText => $"{PageCount} p. · {SizeText}";
}

public sealed partial class PdfWorkspacePageItem : ObservableObject, IDisposable
{
    public PdfWorkspacePageItem(PdfPreviewSource source, int pageIndex, string sourceName, int displayPosition)
    {
        Source = source;
        PageIndex = pageIndex;
        OriginalPageNumber = pageIndex + 1;
        SourceName = sourceName;
        _displayPosition = displayPosition;
    }

    public PdfPreviewSource Source { get; }
    public string Path => Source.Path;
    public int PageIndex { get; }
    public int OriginalPageNumber { get; }
    public string SourceName { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageBadge))]
    private int _displayPosition;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RotationBadge))]
    [NotifyPropertyChangedFor(nameof(HasRotation))]
    private int _rotation;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private bool _isActive;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasThumbnail))]
    private Bitmap? _thumbnail;

    public bool HasThumbnail => Thumbnail is not null;
    public bool HasRotation => Rotation != 0;
    public string PageBadge => DisplayPosition == OriginalPageNumber
        ? $"#{DisplayPosition}"
        : $"#{DisplayPosition} (was p.{OriginalPageNumber})";
    public string RotationBadge => Rotation == 0 ? "" : $"{Rotation}°";
    public PdfPageReference ToReference() => new(Path, PageIndex, Rotation);

    internal void SetThumbnail(byte[] png)
    {
        using var ms = new MemoryStream(png);
        var prev = Thumbnail;
        Thumbnail = new Bitmap(ms);
        prev?.Dispose();
    }

    public void Dispose()
    {
        Thumbnail?.Dispose();
        Thumbnail = null;
    }
}

public sealed partial class PdfToolsPageViewModel : ObservableObject, IDisposable, ISearchablePage
{
    private readonly ILocalizer _loc;
    private readonly UserDataStore _store;
    private readonly IPlatformServices _platform;
    private readonly Dictionary<string, PdfPreviewSource> _previewSources = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _thumbCts;
    private CancellationTokenSource? _previewCts;
    private CancellationTokenSource? _opCts;
    private bool _disposed;

    public PdfToolsPageViewModel(ILocalizer loc, UserDataStore store, IPlatformServices platform)
    {
        _loc = loc;
        _store = store;
        _platform = platform;

        SplitModes =
        [
            new Choice<string>("every", loc["pdf.split_every"]),
            new Choice<string>("parts", loc["pdf.split_parts"]),
            new Choice<string>("range", loc["pdf.split_range"]),
        ];
        _selectedSplitMode = SplitModes[0];
    }

    public string Title => _loc["pdf.title"];
    public string Subtitle => _loc["pdf.subtitle"];

    public ObservableCollection<PdfDocumentEntry> Documents { get; } = [];
    public ObservableCollection<PdfWorkspacePageItem> Pages { get; } = [];
    public ObservableCollection<PdfWorkspacePageItem> VisiblePages { get; } = [];
    public IReadOnlyList<Choice<string>> SplitModes { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDocuments), nameof(CanMerge), nameof(CanEditDocument))]
    private int _documentCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveDocument), nameof(ActiveDocumentName), nameof(CanMerge), nameof(CanEditDocument))]
    private PdfDocumentEntry? _activeDocument;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActivePage), nameof(CanMoveEarlier), nameof(CanMoveLater))]
    private PdfWorkspacePageItem? _activePage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLargePreview))]
    private Bitmap? _largePreview;

    [ObservableProperty] private int _selectedPageCount;
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private bool _includeSourceBookmarks = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSplitEvery), nameof(IsSplitParts), nameof(IsSplitRange))]
    private Choice<string> _selectedSplitMode;

    [ObservableProperty] private decimal _splitCount = 1;
    [ObservableProperty] private string _splitRangeText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditDocument), nameof(CanMerge))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string _statusMessage = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _errorMessage = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLastOutput))]
    private string _lastOutputPath = "";

    // PDF Metadata fields
    [ObservableProperty] private string _metaTitle = "—";
    [ObservableProperty] private string _metaAuthor = "—";
    [ObservableProperty] private string _metaSubject = "—";
    [ObservableProperty] private string _metaCreator = "—";
    [ObservableProperty] private string _metaProducer = "—";
    [ObservableProperty] private string _metaVersion = "—";
    [ObservableProperty] private string _metaPages = "—";
    [ObservableProperty] private string _metaSize = "—";
    [ObservableProperty] private string _metaDates = "—";

    public bool HasDocuments => DocumentCount > 0;
    public bool HasActiveDocument => ActiveDocument is not null;
    public string ActiveDocumentName => ActiveDocument?.FileName ?? "";
    public bool CanMerge => DocumentCount >= 2 && !IsBusy;
    public bool CanEditDocument => Pages.Count > 0 && !IsBusy;
    public bool HasActivePage => ActivePage is not null;
    public bool HasLargePreview => LargePreview is not null;
    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusMessage);
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasLastOutput => !string.IsNullOrWhiteSpace(LastOutputPath) && (File.Exists(LastOutputPath) || Directory.Exists(LastOutputPath));

    public bool IsSplitEvery => SelectedSplitMode.Value == "every";
    public bool IsSplitParts => SelectedSplitMode.Value == "parts";
    public bool IsSplitRange => SelectedSplitMode.Value == "range";

    public bool CanMoveEarlier => ActivePage is not null && Pages.IndexOf(ActivePage) > 0;
    public bool CanMoveLater => ActivePage is not null && Pages.IndexOf(ActivePage) is >= 0 and var idx && idx < Pages.Count - 1;

    partial void OnSearchChanged(string value) => RebuildVisiblePages();

    partial void OnActivePageChanged(PdfWorkspacePageItem? oldValue, PdfWorkspacePageItem? newValue)
    {
        if (oldValue is not null)
            oldValue.IsActive = false;
        if (newValue is not null)
            newValue.IsActive = true;
        OnPropertyChanged(nameof(CanMoveEarlier));
        OnPropertyChanged(nameof(CanMoveLater));
        _ = LoadLargePreviewAsync(newValue);
    }

    public async Task AddPdfFilesAsync(IEnumerable<string> paths)
    {
        ErrorMessage = "";
        StatusMessage = "";
        var toAdd = paths
            .Where(p => !string.IsNullOrWhiteSpace(p)
                     && File.Exists(p)
                     && string.Equals(Path.GetExtension(p), ".pdf", StringComparison.OrdinalIgnoreCase)
                     && Documents.All(d => !string.Equals(d.Path, p, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (toAdd.Count == 0)
            return;

        IsBusy = true;
        try
        {
            var addedEntries = await Task.Run(() =>
            {
                var list = new List<PdfDocumentEntry>(toAdd.Count);
                foreach (var path in toAdd)
                {
                    var count = PdfPageTools.PageCount(path);
                    var bytes = new FileInfo(path).Length;
                    list.Add(new PdfDocumentEntry(path, Path.GetFileName(path), DashboardStats.FormatBytes(bytes), count));
                }
                return list;
            });

            foreach (var entry in addedEntries)
                Documents.Add(entry);
            DocumentCount = Documents.Count;

            if (ActiveDocument is null && Documents.Count > 0)
                await OpenDocumentAsync(Documents[0]);
            else
                StatusMessage = _loc.Format("pdf.loaded_docs", addedEntries.Count);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task SelectDocumentAsync(PdfDocumentEntry? doc)
    {
        if (doc is not null)
            await OpenDocumentAsync(doc);
    }

    [RelayCommand]
    private void MoveDocumentUp(PdfDocumentEntry? doc)
    {
        if (doc is null) return;
        var idx = Documents.IndexOf(doc);
        if (idx > 0)
            Documents.Move(idx, idx - 1);
    }

    [RelayCommand]
    private void MoveDocumentDown(PdfDocumentEntry? doc)
    {
        if (doc is null) return;
        var idx = Documents.IndexOf(doc);
        if (idx >= 0 && idx < Documents.Count - 1)
            Documents.Move(idx, idx + 1);
    }

    [RelayCommand]
    private async Task RemoveDocumentAsync(PdfDocumentEntry? doc)
    {
        if (doc is null) return;
        var wasActive = ReferenceEquals(ActiveDocument, doc);
        Documents.Remove(doc);
        _previewSources.Remove(doc.Path);
        DocumentCount = Documents.Count;
        if (wasActive)
        {
            if (Documents.Count > 0)
                await OpenDocumentAsync(Documents[0]);
            else
                ClearAll();
        }
    }

    [RelayCommand]
    private void ClearAll()
    {
        _thumbCts?.Cancel();
        _previewCts?.Cancel();
        Documents.Clear();
        _previewSources.Clear();
        DisposePageItems();
        VisiblePages.Clear();
        DocumentCount = 0;
        ActiveDocument = null;
        ActivePage = null;
        ReplaceLargePreview(null);
        SelectedPageCount = 0;
        ResetMetadata();
        StatusMessage = "";
        ErrorMessage = "";
        OnPropertyChanged(nameof(CanEditDocument));
    }

    private async Task OpenDocumentAsync(PdfDocumentEntry doc)
    {
        _thumbCts?.Cancel();
        _previewCts?.Cancel();
        ErrorMessage = "";
        ActiveDocument = doc;
        DisposePageItems();
        VisiblePages.Clear();
        ActivePage = null;
        ReplaceLargePreview(null);

        try
        {
            var (meta, source) = await Task.Run(() =>
            {
                var m = PdfPageTools.ReadMetadata(doc.Path);
                if (!_previewSources.TryGetValue(doc.Path, out var src))
                {
                    src = PdfPreviewSource.Open(doc.Path);
                    _previewSources[doc.Path] = src;
                }
                return (m, src);
            });

            ApplyMetadata(meta);

            for (var i = 0; i < source.PageCount; i++)
            {
                var item = new PdfWorkspacePageItem(source, i, doc.FileName, i + 1);
                item.PropertyChanged += OnPageItemPropertyChanged;
                Pages.Add(item);
            }

            RebuildVisiblePages();
            OnPropertyChanged(nameof(CanEditDocument));
            UpdateSelectionCount();
            if (Pages.Count > 0)
                ActivePage = Pages[0];

            await RenderThumbnailsAsync(Pages.ToList());
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    private void OnPageItemPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PdfWorkspacePageItem.IsSelected))
            UpdateSelectionCount();
    }

    private void UpdateSelectionCount() => SelectedPageCount = Pages.Count(p => p.IsSelected);

    [RelayCommand]
    private void SelectAllPages()
    {
        foreach (var p in Pages)
            p.IsSelected = true;
    }

    [RelayCommand]
    private void ClearPageSelection()
    {
        foreach (var p in Pages)
            p.IsSelected = false;
    }

    [RelayCommand]
    private void SelectPage(PdfWorkspacePageItem? item)
    {
        if (item is not null)
            ActivePage = item;
    }

    [RelayCommand]
    private void RotateSelectedLeft() => RotateTargets(-90);

    [RelayCommand]
    private void RotateSelectedRight() => RotateTargets(90);

    [RelayCommand]
    private void RotateAllRight()
    {
        foreach (var page in Pages)
            page.Rotation = ((page.Rotation + 90) % 360 + 360) % 360;
        if (ActivePage is not null)
            _ = LoadLargePreviewAsync(ActivePage);
    }

    private void RotateTargets(int delta)
    {
        var targets = GetTargetPages();
        if (targets.Count == 0)
            return;
        foreach (var page in targets)
            page.Rotation = ((page.Rotation + delta) % 360 + 360) % 360;
        if (ActivePage is not null)
            _ = LoadLargePreviewAsync(ActivePage);
    }

    [RelayCommand]
    private void MovePageEarlier(PdfWorkspacePageItem? page)
    {
        var target = page ?? ActivePage;
        if (target is null) return;
        var idx = Pages.IndexOf(target);
        if (idx <= 0) return;
        Pages.Move(idx, idx - 1);
        ReindexPages();
        RebuildVisiblePages();
        OnPropertyChanged(nameof(CanMoveEarlier));
        OnPropertyChanged(nameof(CanMoveLater));
    }

    [RelayCommand]
    private void MovePageLater(PdfWorkspacePageItem? page)
    {
        var target = page ?? ActivePage;
        if (target is null) return;
        var idx = Pages.IndexOf(target);
        if (idx < 0 || idx >= Pages.Count - 1) return;
        Pages.Move(idx, idx + 1);
        ReindexPages();
        RebuildVisiblePages();
        OnPropertyChanged(nameof(CanMoveEarlier));
        OnPropertyChanged(nameof(CanMoveLater));
    }

    [RelayCommand]
    private void RemoveSelectedPages()
    {
        var targets = GetTargetPages();
        if (targets.Count == 0)
            return;
        if (targets.Count >= Pages.Count)
        {
            ErrorMessage = _loc["pdf.cannot_remove_all"];
            return;
        }
        ErrorMessage = "";
        foreach (var t in targets)
        {
            t.PropertyChanged -= OnPageItemPropertyChanged;
            if (ReferenceEquals(ActivePage, t))
                ActivePage = null;
            Pages.Remove(t);
            t.Dispose();
        }
        ReindexPages();
        RebuildVisiblePages();
        UpdateSelectionCount();
        OnPropertyChanged(nameof(CanEditDocument));
        if (ActivePage is null && Pages.Count > 0)
            ActivePage = Pages[0];
    }

    public async Task MergeDocumentsAsync(string outputPath)
    {
        if (Documents.Count < 2 || string.IsNullOrWhiteSpace(outputPath))
            return;
        await RunPdfOperationAsync(async ct =>
        {
            var sources = Documents.Select(d => d.Path).ToList();
            var bookmarks = IncludeSourceBookmarks;
            await Task.Run(() => PdfPageTools.Merge(sources, outputPath, bookmarks, ct), ct);
            RecordHistory(_loc["pdf.merge_action"], sources, [outputPath]);
            LastOutputPath = outputPath;
            StatusMessage = _loc.Format("pdf.merge_done", sources.Count, Path.GetFileName(outputPath));
        });
    }

    public async Task SaveEditedPdfAsync(string outputPath)
    {
        if (Pages.Count == 0 || string.IsNullOrWhiteSpace(outputPath))
            return;
        await RunPdfOperationAsync(async ct =>
        {
            var refs = Pages.Select(p => p.ToReference()).ToList();
            var sources = refs.Select(r => r.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            await Task.Run(() => PdfPageTools.Save(refs, outputPath, ct), ct);
            RecordHistory(_loc["pdf.save_edited_action"], sources, [outputPath]);
            LastOutputPath = outputPath;
            StatusMessage = _loc.Format("pdf.saved_done", refs.Count, Path.GetFileName(outputPath));
        });
    }

    public async Task ExtractSelectedPagesAsync(string outputPath)
    {
        var targets = GetTargetPages();
        if (targets.Count == 0 || string.IsNullOrWhiteSpace(outputPath))
            return;
        await RunPdfOperationAsync(async ct =>
        {
            var refs = targets.Select(p => p.ToReference()).ToList();
            var sources = refs.Select(r => r.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            await Task.Run(() => PdfPageTools.Save(refs, outputPath, ct), ct);
            RecordHistory(_loc["pdf.extract_action"], sources, [outputPath]);
            LastOutputPath = outputPath;
            StatusMessage = _loc.Format("pdf.extracted_done", refs.Count, Path.GetFileName(outputPath));
        });
    }

    public async Task SplitActiveDocumentAsync(string outputDirectory)
    {
        if (ActiveDocument is null || string.IsNullOrWhiteSpace(outputDirectory))
            return;
        await RunPdfOperationAsync(async ct =>
        {
            var sourcePath = ActiveDocument.Path;
            var count = Math.Max(1, (int)SplitCount);
            string? range = SelectedSplitMode.Value == "range" ? SplitRangeText : null;
            var every = SelectedSplitMode.Value == "every" ? count : 1;
            var parts = SelectedSplitMode.Value == "parts" ? count : 0;

            var written = await Task.Run(() => PdfPageTools.Split(sourcePath, outputDirectory, range, every, parts, ct), ct);
            if (written.Count == 0)
            {
                ErrorMessage = _loc["pdf.split_empty"];
                return;
            }
            RecordHistory(_loc["pdf.split_action"], [sourcePath], written);
            LastOutputPath = outputDirectory;
            StatusMessage = _loc.Format("pdf.split_done", written.Count, outputDirectory);
        });
    }

    public async Task AddPageNumbersAsync(string outputPath)
    {
        if (ActiveDocument is null || string.IsNullOrWhiteSpace(outputPath))
            return;
        await RunPdfOperationAsync(async ct =>
        {
            var sourcePath = ActiveDocument.Path;
            await Task.Run(() => PdfPageTools.AddPageNumbers(sourcePath, outputPath, ct), ct);
            RecordHistory(_loc["pdf.page_numbers_action"], [sourcePath], [outputPath]);
            LastOutputPath = outputPath;
            StatusMessage = _loc.Format("pdf.numbered_done", Path.GetFileName(outputPath));
        });
    }

    [RelayCommand]
    private void OpenLastOutput()
    {
        if (!HasLastOutput)
            return;
        if (Directory.Exists(LastOutputPath))
            _platform.OpenFolder(LastOutputPath);
        else
            _platform.OpenFolderForFile(LastOutputPath);
    }

    private async Task RunPdfOperationAsync(Func<CancellationToken, Task> action)
    {
        if (IsBusy)
            return;
        ErrorMessage = "";
        StatusMessage = "";
        _opCts?.Cancel();
        _opCts?.Dispose();
        _opCts = new CancellationTokenSource();
        IsBusy = true;
        try
        {
            await action(_opCts.Token);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = _loc["toast.cancelled"];
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void RecordHistory(string name, IReadOnlyList<string> sources, IReadOnlyList<string> outputs)
    {
        try
        {
            var entry = HistoryEntry.FromDirectOperation(
                name,
                "pdf",
                sources,
                outputs,
                sourceFormat: "pdf",
                targetFormat: "pdf");
            _store.AddHistory(entry);
        }
        catch
        {
            // History recording failure should not fail the completed PDF output.
        }
    }

    private IReadOnlyList<PdfWorkspacePageItem> GetTargetPages()
    {
        var selected = Pages.Where(p => p.IsSelected).ToList();
        if (selected.Count > 0)
            return selected;
        return ActivePage is not null ? [ActivePage] : [];
    }

    private void ReindexPages()
    {
        for (var i = 0; i < Pages.Count; i++)
            Pages[i].DisplayPosition = i + 1;
    }

    private void RebuildVisiblePages()
    {
        VisiblePages.Clear();
        var q = Search?.Trim() ?? "";
        foreach (var page in Pages)
        {
            if (q.Length == 0
                || page.PageBadge.Contains(q, StringComparison.OrdinalIgnoreCase)
                || page.SourceName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || page.OriginalPageNumber.ToString().Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                VisiblePages.Add(page);
            }
        }
    }

    private async Task RenderThumbnailsAsync(IReadOnlyList<PdfWorkspacePageItem> items)
    {
        _thumbCts?.Cancel();
        _thumbCts?.Dispose();
        var cts = new CancellationTokenSource();
        _thumbCts = cts;
        var ct = cts.Token;

        // Render up to 120 page thumbnails eagerly to keep memory and UI responsive on massive PDFs.
        var toRender = items.Take(120).ToList();
        await Task.Run(() =>
        {
            foreach (var item in toRender)
            {
                if (ct.IsCancellationRequested)
                    return;
                try
                {
                    var preview = item.Source.Preview(item.PageIndex, maxDimension: 220);
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!ct.IsCancellationRequested && !_disposed)
                            item.SetThumbnail(preview.Png);
                    });
                }
                catch
                {
                    // Skip broken thumbnail rather than failing page list.
                }
            }
        }, ct);
    }

    private async Task LoadLargePreviewAsync(PdfWorkspacePageItem? item)
    {
        _previewCts?.Cancel();
        _previewCts?.Dispose();
        if (item is null)
        {
            ReplaceLargePreview(null);
            return;
        }
        var cts = new CancellationTokenSource();
        _previewCts = cts;
        var ct = cts.Token;
        try
        {
            var png = await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                return item.Source.Preview(item.PageIndex, maxDimension: 900).Png;
            }, ct);
            if (ct.IsCancellationRequested || _disposed)
                return;
            using var ms = new MemoryStream(png);
            ReplaceLargePreview(new Bitmap(ms));
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            ReplaceLargePreview(null);
        }
    }

    private void ReplaceLargePreview(Bitmap? next)
    {
        var prev = LargePreview;
        LargePreview = next;
        prev?.Dispose();
    }

    private void ApplyMetadata(PdfDocumentMetadata meta)
    {
        MetaTitle = string.IsNullOrWhiteSpace(meta.Title) ? "—" : meta.Title;
        MetaAuthor = string.IsNullOrWhiteSpace(meta.Author) ? "—" : meta.Author;
        MetaSubject = string.IsNullOrWhiteSpace(meta.Subject) ? "—" : meta.Subject;
        MetaCreator = string.IsNullOrWhiteSpace(meta.Creator) ? "—" : meta.Creator;
        MetaProducer = string.IsNullOrWhiteSpace(meta.Producer) ? "—" : meta.Producer;
        MetaVersion = $"PDF {meta.PdfVersion}";
        MetaPages = meta.PageCount.ToString();
        MetaSize = DashboardStats.FormatBytes(meta.FileSizeBytes);
        MetaDates = (meta.CreatedAt, meta.ModifiedAt) switch
        {
            ({ } c, { } m) => $"{c:yyyy-MM-dd} / {m:yyyy-MM-dd}",
            ({ } c, null) => c.ToString("yyyy-MM-dd HH:mm"),
            (null, { } m) => m.ToString("yyyy-MM-dd HH:mm"),
            _ => "—",
        };
    }

    private void ResetMetadata()
    {
        MetaTitle = "—";
        MetaAuthor = "—";
        MetaSubject = "—";
        MetaCreator = "—";
        MetaProducer = "—";
        MetaVersion = "—";
        MetaPages = "—";
        MetaSize = "—";
        MetaDates = "—";
    }

    private void DisposePageItems()
    {
        foreach (var page in Pages)
        {
            page.PropertyChanged -= OnPageItemPropertyChanged;
            page.Dispose();
        }
        Pages.Clear();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _thumbCts?.Cancel();
        _thumbCts?.Dispose();
        _previewCts?.Cancel();
        _previewCts?.Dispose();
        _opCts?.Cancel();
        _opCts?.Dispose();
        DisposePageItems();
        ReplaceLargePreview(null);
    }
}
