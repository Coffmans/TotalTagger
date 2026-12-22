using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using TotalTagger.ViewModels;

namespace TotalTagger.Views;

public partial class LookupWindow : Window
{
    public LookupWindow() => InitializeComponent();

    private LookupWindowViewModel ViewModel => (LookupWindowViewModel)DataContext!;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        ViewModel.Saved += Close;
        if (ViewModel.SearchCommand.CanExecute(null)) ViewModel.SearchCommand.Execute(null);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape) Close();
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        ViewModel.Dispose();
        base.OnClosed(e);
    }
}
