// Safe, hash-verified duplicate file detection across one or more folders.
// Uses a 3-stage pipeline (size grouping -> partial hash -> full SHA-256) and never deletes files automatically.

using System.Security;
using System.Security.Cryptography;
using Filee.Core.Platform;

namespace Filee.Core.Organizing;

public sealed record DuplicateScanOptions(
    IReadOnlyList<string> Folders,
    bool IncludeSubfolders = true,
    long MinimumBytes = 1);

public sealed record DuplicateFileItem(
    string FullPath,
    string FileName,
    string DirectoryPath,
    long SizeBytes,
    DateTime ModifiedUtc);

public sealed record DuplicateGroup(
    string Sha256Hex,
    long FileSizeBytes,
    IReadOnlyList<DuplicateFileItem> Files)
{
    public long TotalOccupiedBytes => FileSizeBytes * Files.Count;
    public long WastedBytes => FileSizeBytes * Math.Max(0, Files.Count - 1);
}

public sealed record DuplicateScanProgress(int FilesScanned, string StatusText);

public sealed record DuplicateScanResult(
    IReadOnlyList<DuplicateGroup> Groups,
    int FilesScanned,
    long TotalDuplicateBytes,
    long WastedBytes,
    IReadOnlyList<string> InaccessiblePaths);

public static class DuplicateFinder
{
    private const int PartialHashWindowBytes = 64 * 1024;

    public static Task<DuplicateScanResult> ScanAsync(
        DuplicateScanOptions options,
        IProgress<DuplicateScanProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => ScanCore(options, progress, cancellationToken), cancellationToken);

    private static DuplicateScanResult ScanCore(
        DuplicateScanOptions options,
        IProgress<DuplicateScanProgress>? progress,
        CancellationToken ct)
    {
        var inaccessible = new List<string>();
        var files = CollectFiles(options.Folders, options.IncludeSubfolders, options.MinimumBytes, inaccessible, progress, ct);

        var sizeGroups = files
            .GroupBy(f => f.SizeBytes)
            .Where(g => g.Count() > 1)
            .ToList();

        var groups = new List<DuplicateGroup>();
        var candidateCount = sizeGroups.Sum(g => g.Count());
        var hashed = 0;

        foreach (var sizeGroup in sizeGroups)
        {
            ct.ThrowIfCancellationRequested();

            IEnumerable<IGrouping<string, DuplicateFileItem>> partialBuckets;
            if (sizeGroup.Key > PartialHashWindowBytes * 2)
            {
                var withPartial = new List<(string Key, DuplicateFileItem Item)>();
                foreach (var item in sizeGroup)
                {
                    ct.ThrowIfCancellationRequested();
                    if (TryComputePartialHash(item.FullPath, item.SizeBytes, out var partial))
                        withPartial.Add((partial, item));
                    else
                        inaccessible.Add(item.FullPath);
                }
                partialBuckets = withPartial.GroupBy(x => x.Key, x => x.Item).Where(g => g.Count() > 1);
            }
            else
            {
                partialBuckets = [sizeGroup.GroupBy(_ => string.Empty).First()];
            }

            foreach (var bucket in partialBuckets)
            {
                var fullHashes = new Dictionary<string, List<DuplicateFileItem>>(StringComparer.Ordinal);
                foreach (var item in bucket)
                {
                    ct.ThrowIfCancellationRequested();
                    hashed++;
                    if (hashed % 10 == 0 || hashed == candidateCount)
                        progress?.Report(new DuplicateScanProgress(files.Count, $"Verifying hashes ({hashed}/{candidateCount})…"));

                    if (TryComputeSha256(item.FullPath, ct, out var hash))
                    {
                        if (!fullHashes.TryGetValue(hash, out var list))
                        {
                            list = [];
                            fullHashes[hash] = list;
                        }
                        list.Add(item);
                    }
                    else
                    {
                        inaccessible.Add(item.FullPath);
                    }
                }

                foreach (var (hash, copies) in fullHashes)
                {
                    if (copies.Count > 1)
                    {
                        var ordered = copies.OrderBy(c => c.ModifiedUtc).ThenBy(c => c.FullPath, StringComparer.OrdinalIgnoreCase).ToList();
                        groups.Add(new DuplicateGroup(hash, sizeGroup.Key, ordered));
                    }
                }
            }
        }

        var orderedGroups = groups
            .OrderByDescending(g => g.WastedBytes)
            .ThenByDescending(g => g.FileSizeBytes)
            .ToList();

        var totalDupBytes = orderedGroups.Sum(g => g.TotalOccupiedBytes);
        var wastedBytes = orderedGroups.Sum(g => g.WastedBytes);
        return new DuplicateScanResult(
            orderedGroups,
            files.Count,
            totalDupBytes,
            wastedBytes,
            inaccessible.Distinct(FileSystemPaths.Comparer).ToList());
    }

    private static List<DuplicateFileItem> CollectFiles(
        IReadOnlyList<string> roots,
        bool recursive,
        long minBytes,
        List<string> inaccessible,
        IProgress<DuplicateScanProgress>? progress,
        CancellationToken ct)
    {
        var results = new List<DuplicateFileItem>();
        var seenFiles = new HashSet<string>(FileSystemPaths.Comparer);
        var pendingDirs = new Stack<string>();
        var visitedDirs = new HashSet<string>(FileSystemPaths.Comparer);

        foreach (var root in roots.Where(r => !string.IsNullOrWhiteSpace(r)))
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
                        continue; // Avoid symlink cycles

                    if ((attrs & FileAttributes.Directory) != 0)
                    {
                        if (recursive)
                            pendingDirs.Push(entry);
                        continue;
                    }

                    var info = new FileInfo(entry);
                    if (!info.Exists || info.Length < minBytes)
                        continue;

                    if (seenFiles.Add(info.FullName))
                    {
                        results.Add(new DuplicateFileItem(
                            info.FullName,
                            info.Name,
                            info.DirectoryName ?? dir,
                            info.Length,
                            info.LastWriteTimeUtc));
                        if (results.Count % 250 == 0)
                            progress?.Report(new DuplicateScanProgress(results.Count, $"Scanning files ({results.Count})…"));
                    }
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PathTooLongException or SecurityException)
                {
                    inaccessible.Add(entry);
                }
            }
        }

        return results;
    }

    private static bool TryComputePartialHash(string path, long size, out string hashHex)
    {
        hashHex = "";
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, PartialHashWindowBytes);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[PartialHashWindowBytes];

            var readHead = stream.Read(buffer, 0, PartialHashWindowBytes);
            sha.AppendData(buffer, 0, readHead);

            if (size > PartialHashWindowBytes)
            {
                stream.Seek(Math.Max(0, size - PartialHashWindowBytes), SeekOrigin.Begin);
                var readTail = stream.Read(buffer, 0, PartialHashWindowBytes);
                sha.AppendData(buffer, 0, readTail);
            }

            hashHex = Convert.ToHexString(sha.GetCurrentHash());
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PathTooLongException)
        {
            return false;
        }
    }

    private static bool TryComputeSha256(string path, CancellationToken ct, out string hashHex)
    {
        hashHex = "";
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[65536];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                sha.AppendData(buffer, 0, read);
            }
            hashHex = Convert.ToHexString(sha.GetCurrentHash());
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PathTooLongException)
        {
            return false;
        }
    }
}
