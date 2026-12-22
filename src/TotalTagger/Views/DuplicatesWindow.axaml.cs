using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using TotalTagger.ViewModels;

namespace TotalTagger.Views;

public partial class DuplicatesWindow : Window
{
    public DuplicatesWindow() => InitializeComponent();

    private DuplicatesWindowViewModel ViewModel => (DuplicatesWindowViewModel)DataContext!;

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
        if (ViewModel.RecycleCommand.IsRunning) e.Cancel = true;
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        ViewModel.Dispose();
        base.OnClosed(e);
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
