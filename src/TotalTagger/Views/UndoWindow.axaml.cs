using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using TotalTagger.ViewModels;

namespace TotalTagger.Views;

public partial class UndoWindow : Window
{
    public UndoWindow() => InitializeComponent();

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape) Close();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (((UndoWindowViewModel)DataContext!).UndoCommand.IsRunning) e.Cancel = true;
        base.OnClosing(e);
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
