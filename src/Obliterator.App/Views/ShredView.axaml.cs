using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Obliterator.App.ViewModels;

namespace Obliterator.App.Views;

public partial class ShredView : UserControl
{
    public ShredView()
    {
        InitializeComponent();
        DropZone.AddHandler(DragDrop.DragOverEvent, OnDragOver);
        DropZone.AddHandler(DragDrop.DragLeaveEvent, (_, _) => Highlight(false));
        DropZone.AddHandler(DragDrop.DropEvent, OnDrop);
        AddFilesButton.Click += async (_, e) => { e.Handled = true; await PickAsync(folders: false); };
        AddFolderButton.Click += async (_, e) => { e.Handled = true; await PickAsync(folders: true); };
        AddMoreButton.Click += async (_, e) => { e.Handled = true; await PickAsync(folders: false); };
    }

    private ShredViewModel? Vm => DataContext as ShredViewModel;

    private void Highlight(bool on)
    {
        DashedBorder.Stroke = on
            ? (Avalonia.Media.IBrush?)this.FindResource("Ink")
            : (Avalonia.Media.IBrush?)this.FindResource("HairlineStrong");
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
#pragma warning disable CS0618 // Data/DataFormats API is stable on 11.x
        e.DragEffects = e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None;
#pragma warning restore CS0618
        Highlight(e.DragEffects != DragDropEffects.None);
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        Highlight(false);
#pragma warning disable CS0618
        var files = e.Data.GetFiles();
#pragma warning restore CS0618
        if (files is null || Vm is null) return;
        var paths = files.Select(f => f.TryGetLocalPath()).Where(p => p is not null).Cast<string>().ToList();
        await Vm.AddPathsAsync(paths);
    }

    private async Task PickAsync(bool folders)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null || Vm is null) return;
        IEnumerable<IStorageItem> picked = folders
            ? await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose folders to shred", AllowMultiple = true })
            : await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Choose files to shred", AllowMultiple = true });
        var paths = picked.Select(p => p.TryGetLocalPath()).Where(p => p is not null).Cast<string>().ToList();
        await Vm.AddPathsAsync(paths);
    }
}
