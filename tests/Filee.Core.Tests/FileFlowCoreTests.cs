using System.Text;
using Filee.Core.Conversion;
using Filee.Core.History;
using Filee.Core.Organizing;
using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class FileFlowCoreTests
{
    [Fact]
    public void DashboardStats_aggregates_real_history_counts_and_savings()
    {
        var entries = new List<HistoryEntry>
        {
            new()
            {
                JobId = "1",
                State = JobState.Completed,
                Sources = ["a.png", "b.png"],
                Outputs = ["a.jpg", "b.jpg"],
                SourceBytes = 10_000,
                OutputBytes = 4_000,
            },
            new()
            {
                JobId = "2",
                State = JobState.Completed,
                Sources = ["c.wav"],
                Outputs = ["c.flac"],
                SourceBytes = 2_000,
                OutputBytes = 3_500, // larger output should not count as negative savings
            },
            new()
            {
                JobId = "3",
                State = JobState.Failed,
                Sources = ["bad.mp4"],
                SourceBytes = 5_000,
                OutputBytes = 0,
                Failures = [new HistoryFailure { Source = "bad.mp4", ErrorKey = "error.failed" }],
            },
        };

        var stats = DashboardStats.FromHistory(entries);

        Assert.Equal(3, stats.TotalConversions);
        Assert.Equal(4, stats.FilesProcessed);
        Assert.Equal(6_000, stats.StorageSavedBytes);
        Assert.Equal(1, stats.FailedConversions);
    }

    [Fact]
    public async Task DuplicateFinder_verifies_sha256_groups_copies_safely_and_handles_missing_folders()
    {
        using var dir = new TempDir();
        var folderA = Path.Combine(dir.Path, "A");
        var folderB = Path.Combine(dir.Path, "B");
        var missing = Path.Combine(dir.Path, "DoesNotExist");
        Directory.CreateDirectory(folderA);
        Directory.CreateDirectory(folderB);

        var payloadA = Encoding.UTF8.GetBytes("FileFlow duplicate payload content 12345");
        var payloadB = Encoding.UTF8.GetBytes("FileFlow UNIQUE!   payload content 67890");
        Assert.Equal(payloadA.Length, payloadB.Length); // same byte length, different content

        var copy1 = Path.Combine(folderA, "photo_original.bin");
        var copy2 = Path.Combine(folderB, "photo_renamed.bin");
        var sameLenUnique = Path.Combine(folderA, "different_same_size.bin");
        await File.WriteAllBytesAsync(copy1, payloadA, TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(copy2, payloadA, TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(sameLenUnique, payloadB, TestContext.Current.CancellationToken);

        var result = await DuplicateFinder.ScanAsync(
            new DuplicateScanOptions([folderA, folderB, missing]),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Single(result.InaccessiblePaths);
        Assert.Equal(3, result.FilesScanned);
        var group = Assert.Single(result.Groups);
        Assert.Equal(2, group.Files.Count);
        Assert.Equal(payloadA.Length, group.WastedBytes);
        // Scanning must never delete files automatically.
        Assert.True(File.Exists(copy1));
        Assert.True(File.Exists(copy2));
        Assert.True(File.Exists(sameLenUnique));
    }

    [Fact]
    public async Task FolderAnalyzer_computes_breakdown_and_filters_by_extension_and_size()
    {
        using var dir = new TempDir();
        var smallTxt = Path.Combine(dir.Path, "small.txt");
        var largePng = Path.Combine(dir.Path, "hero.png");
        await File.WriteAllBytesAsync(smallTxt, new byte[128], TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(largePng, new byte[4096], TestContext.Current.CancellationToken);

        var scan = await FolderAnalyzer.ScanAsync([dir.Path], cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(2, scan.Files.Count);
        Assert.Equal(4096 + 128, scan.TotalBytes);
        Assert.NotEmpty(scan.Breakdown);

        var pngOnly = FolderAnalyzer.Filter(scan.Files, extension: "png", minSizeBytes: 1024);
        var match = Assert.Single(pngOnly);
        Assert.Equal("hero.png", match.Name);
    }

    [Fact]
    public void UserDataStore_persists_new_FileFlow_settings_and_direct_history_records()
    {
        using var dir = new TempDir();
        var src = Path.Combine(dir.Path, "doc.pdf");
        var outFile = Path.Combine(dir.Path, "doc_numbered.pdf");
        File.WriteAllBytes(src, new byte[1500]);
        File.WriteAllBytes(outFile, new byte[1200]);

        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.PreserveOriginalFiles = false;
        store.Settings.NotifyOnComplete = false;
        store.Settings.NotifyOnError = true;
        store.Settings.StartMinimized = true;
        store.SaveSettings();

        store.AddHistory(HistoryEntry.FromDirectOperation(
            "Add page numbers",
            "pdf",
            [src],
            [outFile],
            sourceFormat: "pdf",
            targetFormat: "pdf"));

        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();

        Assert.False(reloaded.Settings.PreserveOriginalFiles);
        Assert.False(reloaded.Settings.NotifyOnComplete);
        Assert.True(reloaded.Settings.NotifyOnError);
        Assert.True(reloaded.Settings.StartMinimized);

        var entry = Assert.Single(reloaded.History);
        Assert.Equal("pdf", entry.OperationKind);
        Assert.Equal("pdf", entry.SourceFormat);
        Assert.Equal("pdf", entry.TargetFormat);
        Assert.Equal(1500, entry.SourceBytes);
        Assert.Equal(1200, entry.OutputBytes);
    }

    [Fact]
    public async Task ConversionJob_supports_pause_resume_and_per_file_cancellation()
    {
        using var dir = new TempDir();
        var f1 = dir.File("one.png");
        var f2 = dir.File("two.png");
        var job = new ConversionJob([f1, f2], new Preset { Id = "to-jpg", TargetFormat = "jpg" }, "JPG");

        job.Pause();
        Assert.True(job.IsPaused);
        var waitTask = job.WaitIfPausedAsync(TestContext.Current.CancellationToken);
        Assert.False(waitTask.IsCompleted);

        job.Resume();
        Assert.False(job.IsPaused);
        await waitTask;

        job.CancelFile(job.Files[0]);
        Assert.True(job.Files[0].CancellationToken.IsCancellationRequested);
        Assert.False(job.Files[1].CancellationToken.IsCancellationRequested);
    }
}
