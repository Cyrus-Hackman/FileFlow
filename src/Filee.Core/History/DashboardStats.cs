// Real application activity statistics derived strictly from persisted conversion & operation history.

using Filee.Core.Conversion;

namespace Filee.Core.History;

/// <summary>Aggregated metrics shown on the FileFlow Home dashboard.</summary>
public sealed record DashboardStats(
    int TotalConversions,
    int FilesProcessed,
    long StorageSavedBytes,
    int FailedConversions)
{
    public static DashboardStats FromHistory(IEnumerable<HistoryEntry> entries)
    {
        var totalConversions = 0;
        var filesProcessed = 0;
        long storageSaved = 0;
        var failed = 0;

        foreach (var entry in entries)
        {
            totalConversions++;
            var sourceCount = entry.Sources.Count > 0 ? entry.Sources.Count : 1;
            filesProcessed += sourceCount;

            if (entry.State == JobState.Failed)
                failed += Math.Max(1, entry.Failures.Count);
            else if (entry.Failures.Count > 0)
                failed += entry.Failures.Count;
            else if (entry.Errors.Count > 0)
                failed += entry.Errors.Count;

            if (entry.State is JobState.Completed or JobState.CompletedWithErrors
                && entry.OutputBytes > 0
                && entry.SourceBytes > entry.OutputBytes)
            {
                storageSaved += entry.SourceBytes - entry.OutputBytes;
            }
        }

        return new DashboardStats(totalConversions, filesProcessed, storageSaved, failed);
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes <= 0)
            return "0 B";
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0 ? $"{bytes} B" : $"{value:0.#} {units[unit]}";
    }
}
