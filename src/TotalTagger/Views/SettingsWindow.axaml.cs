using Avalonia.Controls;
using Avalonia.Interactivity;
using TotalTagger.ViewModels;

namespace TotalTagger.Views;

public partial class SettingsWindow : Window
{
    public SettingsWindow() => InitializeComponent();

    private SettingsWindowViewModel ViewModel => (SettingsWindowViewModel)DataContext!;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        ViewModel.Saved += Close;
        DiscogsBox.Focus();
    }

    protected override void OnClosed(EventArgs e)
    {
        ViewModel.Dispose();
        base.OnClosed(e);
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
