using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Filee.App.Services;
using Filee.App.ViewModels.Pages;

namespace Filee.App.Views.Pages;

public partial class PdfToolsPage : UserControl
{
    private static readonly FilePickerFileType PdfFileType = new("PDF")
    {
        Patterns = ["*.pdf"],
        MimeTypes = ["application/pdf"],
    };

    public PdfToolsPage()
    {
        InitializeComponent();
        DragDrop.AddDragEnterHandler(this, (_, e) =>
            e.DragEffects = DraggedFiles.Offered(e.DataTransfer) ? DragDropEffects.Copy : DragDropEffects.None);
        DragDrop.AddDragOverHandler(this, (_, e) =>
            e.DragEffects = DraggedFiles.Offered(e.DataTransfer) ? DragDropEffects.Copy : DragDropEffects.None);
        DragDrop.AddDropHandler(this, async (_, e) =>
        {
            var dragged = DraggedFiles.Read(e.DataTransfer, forDrop: true);
            if (dragged.Files.Count == 0)
            {
                e.DragEffects = DragDropEffects.None;
                return;
            }
            e.DragEffects = DragDropEffects.Copy;
            if (DataContext is PdfToolsPageViewModel vm)
                await vm.AddPdfFilesAsync(dragged.Files);
        });
    }

    private async void OnAddPdfs(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } top || DataContext is not PdfToolsPageViewModel vm)
            return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = true,
            FileTypeFilter = [PdfFileType],
        });
        var paths = files.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrEmpty(p)).Select(p => p!).ToList();
        if (paths.Count > 0)
            await vm.AddPdfFilesAsync(paths);
    }

    private async void OnMergePdfs(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } top || DataContext is not PdfToolsPageViewModel vm)
            return;
        if (await PickSavePdfAsync(top, "merged.pdf") is { } path)
            await vm.MergeDocumentsAsync(path);
    }

    private async void OnSaveEditedPdf(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } top || DataContext is not PdfToolsPageViewModel vm)
            return;
        var name = BuildSuggestedName(vm.ActiveDocumentName, "_edited");
        if (await PickSavePdfAsync(top, name) is { } path)
            await vm.SaveEditedPdfAsync(path);
    }

    private async void OnExtractSelectedPages(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } top || DataContext is not PdfToolsPageViewModel vm)
            return;
        var name = BuildSuggestedName(vm.ActiveDocumentName, "_extracted");
        if (await PickSavePdfAsync(top, name) is { } path)
            await vm.ExtractSelectedPagesAsync(path);
    }

    private async void OnAddPageNumbers(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } top || DataContext is not PdfToolsPageViewModel vm)
            return;
        var name = BuildSuggestedName(vm.ActiveDocumentName, "_numbered");
        if (await PickSavePdfAsync(top, name) is { } path)
            await vm.AddPageNumbersAsync(path);
    }

    private async void OnSplitPdf(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } top || DataContext is not PdfToolsPageViewModel vm)
            return;
        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } folder)
            await vm.SplitActiveDocumentAsync(folder);
    }

    private static async Task<string?> PickSavePdfAsync(TopLevel top, string suggestedName)
    {
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = suggestedName,
            DefaultExtension = "pdf",
            FileTypeChoices = [PdfFileType],
        });
        return file?.TryGetLocalPath();
    }

    private static string BuildSuggestedName(string sourceName, string suffix)
    {
        var stem = Path.GetFileNameWithoutExtension(sourceName);
        return (string.IsNullOrWhiteSpace(stem) ? "document" : stem) + suffix + ".pdf";
    }
}
