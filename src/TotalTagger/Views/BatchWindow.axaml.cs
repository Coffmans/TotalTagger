using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using TotalTagger.ViewModels;

namespace TotalTagger.Views;

public partial class BatchWindow : Window
{
    public BatchWindow() => InitializeComponent();

    /// <summary>Prepares the window for a single file.</summary>
    public required Func<AudioFileRow, Task<LookupWindowViewModel>> LookUpAlone { get; init; }

    private BatchWindowViewModel ViewModel => (BatchWindowViewModel)DataContext!;

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        await ViewModel.SearchAsync();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape) Close();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // Lets the current file finish. The user sees what was saved, and can then close.
        if (ViewModel.IsSaving)
        {
            ViewModel.StopCommand.Execute(null);
            e.Cancel = true;
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        ViewModel.Dispose();
        base.OnClosed(e);
    }

    private void OnFilter(object? sender, RoutedEventArgs e) => ViewModel.Filter = (sender as Control)?.Tag as BatchState?;

    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    private async void OnLookUpAlone(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedItem is not { } item) return;
        var lookup = await LookUpAlone(item.File);
        lookup.Saved += () => ViewModel.MarkAsSaved(item);
        await new LookupWindow { DataContext = lookup }.ShowDialog(this);
    }
}
