using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Filee.App.Services;
using Filee.App.ViewModels.Pages;

namespace Filee.App.Views.Pages;

public partial class CompressPage : UserControl
{
    public CompressPage()
    {
        InitializeComponent();
        DragDrop.AddDragEnterHandler(CompressDropZone, (_, e) =>
        {
            var hasFiles = DraggedFiles.Offered(e.DataTransfer);
            e.DragEffects = hasFiles ? DragDropEffects.Copy : DragDropEffects.None;
            if (hasFiles)
                CompressDropZone.Classes.Add("over");
        });
        DragDrop.AddDragOverHandler(CompressDropZone, (_, e) =>
            e.DragEffects = DraggedFiles.Offered(e.DataTransfer) ? DragDropEffects.Copy : DragDropEffects.None);
        DragDrop.AddDragLeaveHandler(CompressDropZone, (_, _) => CompressDropZone.Classes.Remove("over"));
        DragDrop.AddDropHandler(CompressDropZone, (_, e) =>
        {
            CompressDropZone.Classes.Remove("over");
            var dragged = DraggedFiles.Read(e.DataTransfer, forDrop: true);
            if (dragged.Files.Count == 0)
            {
                e.DragEffects = DragDropEffects.None;
                return;
            }
            e.DragEffects = DragDropEffects.Copy;
            if (DataContext is CompressPageViewModel vm)
                vm.AddFiles(dragged.Files);
        });
    }

    private async void OnAddFiles(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } top || DataContext is not CompressPageViewModel vm)
            return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = true });
        var paths = files.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrEmpty(p)).Select(p => p!).ToList();
        if (paths.Count > 0)
            vm.AddFiles(paths);
    }

    private async void OnBrowseOutput(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } top || DataContext is not CompressPageViewModel vm)
            return;
        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path)
            vm.CustomFolder = path;
    }
}
