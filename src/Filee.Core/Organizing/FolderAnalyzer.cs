// Folder storage analyzer and safe file filtering service for FileFlow's Organize workspace.

using System.Security;
using Filee.Core.Formats;
using Filee.Core.Platform;

namespace Filee.Core.Organizing;

public sealed record ScannedFileInfo(
    string FullPath,
    string Name,
    string DirectoryPath,
    string Extension,
    FormatCategory? Category,
    long SizeBytes,
    DateTime ModifiedUtc);

public sealed record FileTypeBreakdown(
    string Label,
    int FileCount,
    long TotalBytes,
    double SharePercent);

public sealed record FolderScanResult(
    IReadOnlyList<ScannedFileInfo> Files,
    IReadOnlyList<FileTypeBreakdown> Breakdown,
    long TotalBytes,
    IReadOnlyList<string> InaccessiblePaths);

public static class FolderAnalyzer
{
    public static Task<FolderScanResult> ScanAsync(
        IReadOnlyList<string> folders,
        bool includeSubfolders = true,
        IProgress<int>? filesScannedProgress = null,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => ScanCore(folders, includeSubfolders, filesScannedProgress, cancellationToken), cancellationToken);

    private static FolderScanResult ScanCore(
        IReadOnlyList<string> folders,
        bool includeSubfolders,
        IProgress<int>? progress,
        CancellationToken ct)
    {
        var files = new List<ScannedFileInfo>();
        var inaccessible = new List<string>();
        var seenFiles = new HashSet<string>(FileSystemPaths.Comparer);
        var pendingDirs = new Stack<string>();
        var visitedDirs = new HashSet<string>(FileSystemPaths.Comparer);

        foreach (var root in folders.Where(f => !string.IsNullOrWhiteSpace(f)))
        {
            if (Directory.Exists(root))
                pendingDirs.Push(Path.GetFullPath(root));
            else
                inaccessible.Add(root);
        }

        while (pendingDirs.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = pendingDirs.Pop();
            if (!visitedDirs.Add(dir))
                continue;

            IEnumerable<string> entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(dir);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PathTooLongException or SecurityException)
            {
                inaccessible.Add(dir);
                continue;
            }

            foreach (var entry in entries)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var attrs = File.GetAttributes(entry);
                    if ((attrs & FileAttributes.ReparsePoint) != 0)
                        continue;

                    if ((attrs & FileAttributes.Directory) != 0)
                    {
                        if (includeSubfolders)
                            pendingDirs.Push(entry);
                        continue;
                    }

                    var info = new FileInfo(entry);
                    if (!info.Exists || !seenFiles.Add(info.FullName))
                        continue;

                    var ext = info.Extension.TrimStart('.').ToLowerInvariant();
                    var detected = FormatRegistry.Detect(info.FullName);
                    files.Add(new ScannedFileInfo(
                        info.FullName,
                        info.Name,
                        info.DirectoryName ?? dir,
                        ext,
                        detected?.Category,
                        info.Length,
                        info.LastWriteTimeUtc));

                    if (files.Count % 250 == 0)
                        progress?.Report(files.Count);
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PathTooLongException or SecurityException)
                {
                    inaccessible.Add(entry);
                }
            }
        }

        var totalBytes = files.Sum(f => f.SizeBytes);
        var breakdown = files
            .GroupBy(f => f.Category?.ToString() ?? (string.IsNullOrWhiteSpace(f.Extension) ? "Other" : f.Extension.ToUpperInvariant()))
            .Select(g =>
            {
                var sum = g.Sum(x => x.SizeBytes);
                var share = totalBytes > 0 ? Math.Round(sum * 100.0 / totalBytes, 1) : 0;
                return new FileTypeBreakdown(g.Key, g.Count(), sum, share);
            })
            .OrderByDescending(b => b.TotalBytes)
            .ThenByDescending(b => b.FileCount)
            .ToList();

        return new FolderScanResult(
            files.OrderByDescending(f => f.SizeBytes).ToList(),
            breakdown,
            totalBytes,
            inaccessible.Distinct(FileSystemPaths.Comparer).ToList());
    }

    public static IReadOnlyList<ScannedFileInfo> Filter(
        IEnumerable<ScannedFileInfo> files,
        string? searchQuery = null,
        string? extension = null,
        long? minSizeBytes = null,
        long? maxSizeBytes = null,
        DateTime? modifiedAfterUtc = null)
    {
        var query = searchQuery?.Trim();
        var ext = extension?.Trim().TrimStart('.').ToLowerInvariant();

        return files.Where(f =>
            (string.IsNullOrEmpty(query) || f.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || f.DirectoryPath.Contains(query, StringComparison.OrdinalIgnoreCase))
            && (string.IsNullOrEmpty(ext) || string.Equals(ext, "all", StringComparison.OrdinalIgnoreCase) || string.Equals(f.Extension, ext, StringComparison.OrdinalIgnoreCase))
            && (!minSizeBytes.HasValue || f.SizeBytes >= minSizeBytes.Value)
            && (!maxSizeBytes.HasValue || f.SizeBytes <= maxSizeBytes.Value)
            && (!modifiedAfterUtc.HasValue || f.ModifiedUtc >= modifiedAfterUtc.Value))
            .ToList();
    }
}
