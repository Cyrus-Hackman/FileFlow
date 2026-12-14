// A finished conversion job as shown on the Home page ("Recent conversions").

using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;

namespace Filee.Core.History;

/// <summary>Persisted summary of a finished job.</summary>
public sealed class HistoryEntry
{
    public string JobId { get; set; } = "";
    public DateTime FinishedAt { get; set; }
    public string PresetId { get; set; } = "";
    public string PresetName { get; set; } = "";

    /// <summary>
    /// The built-in preset's name key when the job showed its translated name, so the entry follows the language Filee
    /// is in now (#744); null for the user's own names and in entries from before.
    /// </summary>
    public string? PresetNameKey { get; set; }
    public JobState State { get; set; }
    public List<string> Sources { get; set; } = [];
    public List<string> Outputs { get; set; } = [];

    /// <summary>Detected source format or extension (e.g. "JPG", "PDF", "MIXED").</summary>
    public string? SourceFormat { get; set; }

    /// <summary>Target format id/extension (e.g. "PNG", "PDF").</summary>
    public string? TargetFormat { get; set; }

    /// <summary>Total input file size in bytes (when files exist or were recorded).</summary>
    public long SourceBytes { get; set; }

    /// <summary>Total output file size in bytes (when outputs exist or were recorded).</summary>
    public long OutputBytes { get; set; }

    /// <summary>Operation kind ("convert", "compress", "pdf-merge", "pdf-split", "pdf-edit").</summary>
    public string? OperationKind { get; set; }

    /// <summary>The watch folder (<see cref="Watching.WatchRule.Id"/>) the job came from, or null.</summary>
    public string? WatchRuleId { get; set; }

    /// <summary>Files that failed, with the reason.</summary>
    public List<HistoryFailure> Failures { get; set; } = [];

    /// <summary>
    /// The preset as the job ran it (save location already decided, a watch folder's output folder included), kept
    /// when files failed: they can be converted again the same way even after the preset was changed or deleted. Its PDF
    /// password is left out (<see cref="PdfOptions.PasswordLeftOut"/>).
    /// </summary>
    public Preset? Preset { get; set; }

    /// <summary>"file: error" lines written by Filee 1.7 and earlier; read for entries without <see cref="Failures"/>.</summary>
    public List<string> Errors { get; set; } = [];

    /// <summary>
    /// The results Undo sends to the Recycle Bin / Trash, as they were when the job finished: Undo is offered only while
    /// each one is still there unchanged (#553). Empty when there is nothing to undo, and in entries from before Undo.
    /// </summary>
    public List<HistoryOutput> Undoable { get; set; } = [];

    /// <summary>
    /// "Replace the original" or "Move the original to the Recycle Bin / Trash" sent a source there; Undo says it is
    /// still there.
    /// </summary>
    public bool OriginalsInTrash { get; set; }

    /// <summary>Undo moved the results to the Recycle Bin / Trash.</summary>
    public bool Undone { get; set; }

    public static HistoryEntry From(ConversionJob job)
    {
        var failures = job.Files
            .Where(f => f.State == FileState.Failed)
            .Select(f => new HistoryFailure { Source = f.SourcePath, ErrorKey = f.ErrorKey, ErrorDetail = f.ErrorDetail })
            .ToList();
        var sourceFormat = DetectSourceFormat(job.Sources);
        var targetFormat = DetectTargetFormat(job);
        var sourceBytes = SumSourceBytes(job);
        var outputBytes = SumOutputBytes(job);
        var operationKind = DetectOperationKind(job);
        return new HistoryEntry
        {
            JobId = job.Id,
            FinishedAt = DateTime.Now,
            PresetId = job.Preset.Id,
            PresetName = job.PresetDisplayName,
            State = job.State,
            Sources = [.. job.Sources],
            Outputs = [.. job.Outputs],
            SourceFormat = sourceFormat,
            TargetFormat = targetFormat,
            SourceBytes = sourceBytes,
            OutputBytes = outputBytes,
            OperationKind = operationKind,
            Failures = failures,
            // history.json isn't the place for a PDF password: a retry takes it from the preset again. No Retry for
            // parts of a picture to hide, marks drawn on it, a background set behind it or metadata changes: a Filee
            // from before them would write the file as it is. Nor for a marked video frame's copy: its note and video
            // aren't kept in the history, and the frame is gone once Filee quits.
            Preset = failures.Count > 0 && !job.Preset.Image.HidesAreas && !job.Preset.Image.HasAnnotations && !job.Preset.Image.HasFrame
                     && !job.Preset.Image.AddsBackdrop && !job.Preset.EditsMetadata
                ? job.Preset.Clone().WithoutPassword(mark: true)
                : null,
            Undoable = UndoableOutputs(job),
            OriginalsInTrash = job.Files.Any(f => f.OriginalInTrash),
        };
    }

    /// <summary>Creates a history entry for direct workspace operations (PDF Tools, Batch Compression, etc.).</summary>
    public static HistoryEntry FromDirectOperation(
        string operationName,
        string operationKind,
        IReadOnlyList<string> sources,
        IReadOnlyList<string> outputs,
        string? sourceFormat = null,
        string? targetFormat = null,
        long? sourceBytes = null,
        long? outputBytes = null,
        JobState state = JobState.Completed,
        List<HistoryFailure>? failures = null)
    {
        return new HistoryEntry
        {
            JobId = Guid.NewGuid().ToString("N")[..10],
            FinishedAt = DateTime.Now,
            PresetId = operationKind,
            PresetName = operationName,
            State = state,
            Sources = [.. sources],
            Outputs = [.. outputs],
            SourceFormat = sourceFormat ?? DetectSourceFormat(sources),
            TargetFormat = targetFormat ?? DetectSourceFormat(outputs),
            SourceBytes = sourceBytes ?? SumExistingFileBytes(sources),
            OutputBytes = outputBytes ?? SumExistingFileBytes(outputs),
            OperationKind = operationKind,
            Failures = failures ?? [],
        };
    }

    private static string DetectSourceFormat(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
            return "";
        var formats = paths
            .Select(p => FormatRegistry.Detect(p)?.Id ?? Path.GetExtension(p).TrimStart('.'))
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.ToUpperInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return formats.Count switch
        {
            0 => "",
            1 => formats[0],
            _ => "MIXED",
        };
    }

    private static string DetectTargetFormat(ConversionJob job)
    {
        var firstOutput = job.Outputs.FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(firstOutput))
        {
            var ext = FormatRegistry.Detect(firstOutput)?.Id ?? Path.GetExtension(firstOutput).TrimStart('.');
            if (!string.IsNullOrWhiteSpace(ext))
                return ext.ToUpperInvariant();
        }
        var target = job.Preset.TargetFormat;
        if (string.IsNullOrWhiteSpace(target) || target is BuiltInData.SameAsSource or BuiltInData.SameAsAudio)
            return DetectSourceFormat(job.Sources);
        return target.ToUpperInvariant();
    }

    private static long SumSourceBytes(ConversionJob job)
    {
        long total = 0;
        foreach (var file in job.Files)
        {
            if (file.SourceBytes > 0)
                total += file.SourceBytes;
            else if (!file.IsFolder && File.Exists(file.SourcePath))
                total += SafeFileLength(file.SourcePath);
        }
        return total;
    }

    private static long SumOutputBytes(ConversionJob job)
    {
        long total = 0;
        var seen = new HashSet<string>(Platform.FileSystemPaths.Comparer);
        foreach (var file in job.Files)
        {
            if (file.OutputBytes > 0 && file.Outputs.Count <= 1)
            {
                if (file.Outputs.Count == 0 || seen.Add(file.Outputs[0]))
                    total += file.OutputBytes;
                continue;
            }
            foreach (var output in file.Outputs)
            {
                if (seen.Add(output) && File.Exists(output))
                    total += SafeFileLength(output);
            }
        }
        return total;
    }

    private static long SumExistingFileBytes(IReadOnlyList<string> paths)
    {
        long total = 0;
        foreach (var path in paths.Distinct(Platform.FileSystemPaths.Comparer))
        {
            if (File.Exists(path))
                total += SafeFileLength(path);
        }
        return total;
    }

    private static long SafeFileLength(string path)
    {
        try { return new FileInfo(path).Length; }
        catch (IOException) { return 0; }
        catch (UnauthorizedAccessException) { return 0; }
    }

    private static string DetectOperationKind(ConversionJob job)
    {
        if (job.Preset.Pdf.MergeIntoSingle)
            return "pdf-merge";
        if (job.Preset.Pdf.SplitPages)
            return "pdf-split";
        if (job.Preset.AskCompression
            || job.Preset.Id.Contains("compress", StringComparison.OrdinalIgnoreCase)
            || job.Preset.NameKey?.Contains("compress", StringComparison.OrdinalIgnoreCase) == true
            || job.Preset.Pdf.Compression != PdfCompression.None)
            return "compress";
        return "convert";
    }

    /// <summary>
    /// More results than this ("Save every frame", a long PDF split into pages) get no Undo, so history.json stays
    /// small and an Undo never takes minutes.
    /// </summary>
    public const int MaxUndoable = 500;

    private static List<HistoryOutput> UndoableOutputs(ConversionJob job)
    {
        var outputs = new List<HistoryOutput>();
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var file in job.Files)
        {
            foreach (var output in file.Outputs)
            {
                // A source left as it was ("Only if smaller" with "Replace the original") is the user's file, not a result.
                if (!file.OriginalInTrash && string.Equals(Path.GetFullPath(output), Path.GetFullPath(file.SourcePath), Platform.FileSystemPaths.Comparison))
                    continue;
                // An output folder (Extract), or a document whose pictures Pandoc wrote into "<name>_files" beside it
                // (not one of the outputs): Undo only moves files, so the whole job gets none rather than half of it.
                if (!File.Exists(output)
                    || Directory.Exists(Path.Combine(Path.GetDirectoryName(output)!, Path.GetFileNameWithoutExtension(output) + "_files")))
                    return [];
                if (!seen.Add(output))
                    continue;
                if (outputs.Count == MaxUndoable)
                    return [];
                var info = new FileInfo(output);
                outputs.Add(new HistoryOutput { Path = output, Length = info.Length, WrittenUtc = info.LastWriteTimeUtc });
            }
        }
        return outputs;
    }
}

/// <summary>A result as the job left it, so Undo never moves a file that was changed or replaced since.</summary>
public sealed class HistoryOutput
{
    public string Path { get; set; } = "";
    public long Length { get; set; }
    public DateTime WrittenUtc { get; set; }

    /// <summary>Undo moved it to the Recycle Bin / Trash, also when a later result was refused there.</summary>
    public bool Trashed { get; set; }

    /// <summary>Still there, the same size and last written at the same time.</summary>
    public bool Unchanged()
    {
        var info = new FileInfo(Path);
        return info.Exists && info.Length == Length && info.LastWriteTimeUtc == WrittenUtc;
    }
}

/// <summary>A file a job couldn't convert.</summary>
public sealed class HistoryFailure
{
    /// <summary>Full path of the source file.</summary>
    public string Source { get; set; } = "";

    /// <summary>Localization key of the reason (e.g. <c>error.no_route</c>).</summary>
    public string? ErrorKey { get; set; }

    /// <summary>Detail of the reason (an engine's message, the formats of a missing route).</summary>
    public string? ErrorDetail { get; set; }
}
