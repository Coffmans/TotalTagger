using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using TotalTagger.ViewModels;

namespace TotalTagger.Views;

public partial class RemoveTagsWindow : Window
{
    public RemoveTagsWindow() => InitializeComponent();

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape) Close();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // The user sees what was done, and can then close.
        if (DataContext is RemoveTagsWindowViewModel { RemoveCommand.IsRunning: true } viewModel)
        {
            viewModel.StopCommand.Execute(null);
            e.Cancel = true;
        }

        base.OnClosing(e);
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
