using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using TagDisplay.Core;
using TotalTagger.ViewModels;

namespace TotalTagger.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DragDrop.AddDragOverHandler(this, OnDragOver);
        DragDrop.AddDropHandler(this, OnDrop);

        // The grid uses Enter to move down a row, so this has to see the key first.
        FileGrid.AddHandler(KeyDownEvent, OnGridKeyDown, RoutingStrategies.Tunnel);
    }

    private MainWindowViewModel ViewModel => (MainWindowViewModel)DataContext!;

    private async void OnOpenFolder(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Open a folder of audio files",
        });
        await OpenAsync(folders);
    }

    private async void OnOpenFiles(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open audio files",
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("Audio files") { Patterns = AudioScanner.FilePatterns }],
        });
        await OpenAsync(files);
    }

    private static void OnDragOver(object? sender, DragEventArgs e) =>
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;

    private async void OnDrop(object? sender, DragEventArgs e) => await OpenAsync(e.DataTransfer.TryGetFiles() ?? []);

    private Task OpenAsync(IEnumerable<IStorageItem> items) =>
        ViewModel.OpenAsync([.. items.Select(item => item.TryGetLocalPath()).OfType<string>()]);

    private async void OnGridDoubleTapped(object? sender, TappedEventArgs e)
    {
        // Ignore double-clicks on column headers and empty space.
        if ((e.Source as Control)?.FindAncestorOfType<DataGridRow>(includeSelf: true) is not null) await PlaySelectedAsync();
    }

    private async void OnGridKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Space)) return;
        e.Handled = true;
        await PlaySelectedAsync();
    }

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e is not { Key: Key.L, KeyModifiers: KeyModifiers.Control }) return;
        e.Handled = true;
        await LookUpAsync();
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e) =>
        ViewModel.SelectedFiles = [.. FileGrid.SelectedItems.OfType<AudioFileRow>()];

    private void OnShowChanged(object? sender, SelectionChangedEventArgs e)
    {
        // Also raised while the window is being created.
        if (DataContext is MainWindowViewModel viewModel) viewModel.Show = (ListFilter)ShowBox.SelectedIndex;
    }

    private async void OnUndo(object? sender, RoutedEventArgs e) =>
        await ShowAsync(new UndoWindow { DataContext = ViewModel.ShowUndo() });

    private async void OnSettings(object? sender, RoutedEventArgs e) =>
        await new SettingsWindow { DataContext = ViewModel.ShowSettings() }.ShowDialog(this);

    private async void OnFindDuplicates(object? sender, RoutedEventArgs e) =>
        await ShowAsync(new DuplicatesWindow { DataContext = ViewModel.FindDuplicates() });

    private async void OnRemoveTags(object? sender, RoutedEventArgs e) =>
        await ShowAsync(new RemoveTagsWindow { DataContext = ViewModel.RemoveTags(ViewModel.FilesToLookUp) });

    private async Task ShowAsync(Window dialog)
    {
        await dialog.ShowDialog(this);
        if (ViewModel.Show != ListFilter.All) await ViewModel.RefreshListAsync();
    }

    private async void OnLookUp(object? sender, RoutedEventArgs e) => await LookUpAsync();

    private async Task LookUpAsync()
    {
        if (!ViewModel.CanLookUp || OwnedWindows.Count > 0) return;
        var files = ViewModel.FilesToLookUp;
        if (files.Count > 1)
        {
            await ShowAsync(new BatchWindow { DataContext = ViewModel.LookUpBatch(files), LookUpAlone = ViewModel.LookUpAsync });
            return;
        }

        var lookup = await ViewModel.LookUpAsync(files[0]);
        if (OwnedWindows.Count == 0) await ShowAsync(new LookupWindow { DataContext = lookup });
    }

    private async Task PlaySelectedAsync()
    {
        if (ViewModel.PlaySelectedCommand.CanExecute(null)) await ViewModel.PlaySelectedCommand.ExecuteAsync(null);
    }
}
