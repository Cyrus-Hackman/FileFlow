using System.Text;
using Avalonia.Headless.XUnit;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.App.ViewModels.Pages;
using Filee.Core.Conversion;
using Filee.Core.History;
using Filee.Core.Localization;
using Filee.Core.Platform;
using Filee.Core.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace Filee.App.Tests;

public class FileFlowUiAndViewModelTests
{
    private static UserDataStore CreateTempStore(out string directory)
    {
        directory = Directory.CreateTempSubdirectory("fileflow-app-test-").FullName;
        var store = new UserDataStore(directory);
        store.Load();
        return store;
    }

    private static string CreateTwoPagePdf(string directory, string name)
    {
        var path = Path.Combine(directory, name);
        using var doc = new PdfDocument();
        doc.Info.Title = "FileFlow Test PDF";
        doc.Info.Author = "FileFlow Suite";
        for (var i = 0; i < 2; i++)
        {
            var page = doc.AddPage();
            page.Width = XUnit.FromPoint(300);
            page.Height = XUnit.FromPoint(400);
        }
        doc.Save(path);
        return path;
    }

    [AvaloniaFact]
    public void MainWindow_exposes_all_seven_FileFlow_pages_and_toggles_theme()
    {
        TestServices.EnsureInitialized("en");
        var store = CreateTempStore(out var dir);
        try
        {
            using var vm = new MainWindowViewModel(
                AppHost.Services,
                AppHost.Get<ILocalizer>(),
                AppHost.Get<UpdateService>(),
                store);

            Assert.Equal(
                ["home", "convert", "compress", "organize", "pdf", "history", "settings"],
                vm.Items.Select(i => i.Key).ToArray());

            Assert.IsType<HomePageViewModel>(vm.CurrentPage);

            vm.Navigate("convert");
            Assert.IsType<ConvertPageViewModel>(vm.CurrentPage);

            vm.Navigate("compress");
            Assert.IsType<CompressPageViewModel>(vm.CurrentPage);

            vm.Navigate("organize");
            Assert.IsType<OrganizePageViewModel>(vm.CurrentPage);

            vm.Navigate("pdf");
            Assert.IsType<PdfToolsPageViewModel>(vm.CurrentPage);

            vm.Navigate("history");
            Assert.IsType<HistoryPageViewModel>(vm.CurrentPage);

            vm.Navigate("settings");
            Assert.IsType<GeneralPageViewModel>(vm.CurrentPage);

            vm.Navigate("theme");
            Assert.IsType<ThemePageViewModel>(vm.CurrentPage);

            vm.Navigate("about");
            Assert.IsType<AboutPageViewModel>(vm.CurrentPage);

            var initialMode = store.Settings.Theme.Mode;
            vm.ToggleThemeCommand.Execute(null);
            Assert.NotEqual(initialMode, store.Settings.Theme.Mode);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [AvaloniaFact]
    public void HomePage_displays_real_statistics_computed_from_history()
    {
        TestServices.EnsureInitialized("en");
        var store = CreateTempStore(out var dir);
        try
        {
            store.AddHistory(new HistoryEntry
            {
                JobId = "h1",
                FinishedAt = DateTime.Now,
                PresetName = "Compress",
                State = JobState.Completed,
                Sources = ["a.png", "b.png"],
                Outputs = ["a_c.png", "b_c.png"],
                SourceBytes = 20_480,
                OutputBytes = 10_240,
            });
            store.AddHistory(new HistoryEntry
            {
                JobId = "h2",
                FinishedAt = DateTime.Now,
                PresetName = "Video",
                State = JobState.Failed,
                Sources = ["clip.mp4"],
                Failures = [new HistoryFailure { Source = "clip.mp4", ErrorKey = "error.failed" }],
            });

            using var vm = new HomePageViewModel(
                store,
                AppHost.Get<ILocalizer>(),
                AppHost.Get<IPlatformServices>(),
                AppHost.Get<StagedFiles>());

            Assert.Equal(2, vm.TotalConversions);
            Assert.Equal(3, vm.FilesProcessed);
            Assert.Equal(1, vm.FailedConversions);
            Assert.Equal("10 KB", vm.StorageSavedText);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [AvaloniaFact]
    public void HistoryPage_searches_filters_and_requires_confirmation_before_clear()
    {
        TestServices.EnsureInitialized("en");
        var store = CreateTempStore(out var dir);
        try
        {
            store.AddHistory(HistoryEntry.FromDirectOperation(
                "IMG compress",
                "compress",
                ["banner.png"],
                ["banner_small.png"],
                sourceFormat: "png",
                targetFormat: "png",
                sourceBytes: 10_000,
                outputBytes: 4_000,
                state: JobState.Completed));

            store.AddHistory(new HistoryEntry
            {
                JobId = "err1",
                FinishedAt = DateTime.Now.AddMinutes(1),
                PresetName = "PDF Convert",
                State = JobState.Failed,
                Sources = ["broken.pdf"],
                SourceFormat = "pdf",
                TargetFormat = "docx",
                Failures = [new HistoryFailure { Source = "broken.pdf", ErrorKey = "error.failed" }],
            });

            using var vm = new HistoryPageViewModel(store, AppHost.Get<ILocalizer>(), AppHost.Get<IPlatformServices>());
            Assert.Equal(2, vm.Records.Count);

            vm.Search = "banner";
            Assert.Single(vm.Records);
            vm.Search = "";
            Assert.Equal(2, vm.Records.Count);

            vm.RequestClearCommand.Execute(null);
            Assert.True(vm.IsConfirmingClear);
            Assert.Equal(2, store.History.Count); // must not clear before confirmation

            vm.ConfirmClearCommand.Execute(null);
            Assert.False(vm.IsConfirmingClear);
            Assert.Empty(store.History);
            Assert.Empty(vm.Records);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task OrganizePage_detects_duplicates_safely_and_never_deletes_without_confirm()
    {
        TestServices.EnsureInitialized("en");
        var dir = Directory.CreateTempSubdirectory("fileflow-org-test-").FullName;
        try
        {
            var data = Encoding.UTF8.GetBytes("FileFlow duplicate safety payload!");
            var f1 = Path.Combine(dir, "copy1.txt");
            var f2 = Path.Combine(dir, "copy2.txt");
            await File.WriteAllBytesAsync(f1, data);
            await File.WriteAllBytesAsync(f2, data);

            using var vm = new OrganizePageViewModel(AppHost.Get<ILocalizer>(), AppHost.Get<IPlatformServices>());
            vm.AddFolders([dir]);
            await vm.ScanCommand.ExecuteAsync(null);

            var group = Assert.Single(vm.DuplicateGroups);
            group.SelectDuplicatesKeepOldestCommand.Execute(null);
            Assert.Equal(1, vm.SelectedDuplicateCount);

            vm.RequestTrashSelectedDuplicatesCommand.Execute(null);
            Assert.True(vm.IsConfirmingDuplicateTrash);
            Assert.True(File.Exists(f1));
            Assert.True(File.Exists(f2));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task PdfToolsPage_loads_pdf_metadata_rotates_reorders_and_protects_last_page()
    {
        TestServices.EnsureInitialized("en");
        var store = CreateTempStore(out var dir);
        try
        {
            var pdfPath = CreateTwoPagePdf(dir, "sample.pdf");
            using var vm = new PdfToolsPageViewModel(store is not null ? AppHost.Get<ILocalizer>() : throw new InvalidOperationException(), store, AppHost.Get<IPlatformServices>());
            await vm.AddPdfFilesAsync([pdfPath]);

            Assert.True(vm.HasDocuments);
            Assert.Equal("2", vm.MetaPages);
            Assert.Equal("FileFlow Test PDF", vm.MetaTitle);
            Assert.Equal(2, vm.Pages.Count);

            vm.RotateSelectedRightCommand.Execute(null);
            Assert.Equal(90, vm.Pages[0].Rotation);

            vm.MovePageLaterCommand.Execute(vm.Pages[0]);
            Assert.Equal(2, vm.Pages[0].OriginalPageNumber);

            vm.SelectAllPagesCommand.Execute(null);
            vm.RemoveSelectedPagesCommand.Execute(null);
            Assert.Equal(2, vm.Pages.Count); // refuses to remove all pages
            Assert.True(vm.HasError);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [AvaloniaFact]
    public void GeneralPage_persists_new_FileFlow_preferences()
    {
        TestServices.EnsureInitialized("en");
        var store = CreateTempStore(out var dir);
        try
        {
            using var vm = new GeneralPageViewModel(
                store,
                AppHost.Get<ILocalizer>(),
                AppHost.Get<IPlatformServices>(),
                NullLogger<GeneralPageViewModel>.Instance);

            vm.PreserveOriginalFiles = false;
            vm.NotifyOnComplete = false;
            vm.NotifyOnError = false;
            vm.StartMinimized = true;

            var reloaded = new UserDataStore(dir);
            reloaded.Load();
            Assert.False(reloaded.Settings.PreserveOriginalFiles);
            Assert.False(reloaded.Settings.NotifyOnComplete);
            Assert.False(reloaded.Settings.NotifyOnError);
            Assert.True(reloaded.Settings.StartMinimized);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
