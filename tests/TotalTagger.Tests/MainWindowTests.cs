using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TagDisplay.Playback;
using TagDisplay.Tests;
using TotalTagger.Lookup;
using TotalTagger.Tests;
using TotalTagger.Undo;
using TotalTagger.ViewModels;
using TotalTagger.Views;

[assembly: AvaloniaTestApplication(typeof(TestAppBuilder))]

namespace TotalTagger.Tests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        .WithInterFont()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

public class MainWindowTests
{
    [AvaloniaFact]
    public async Task Opening_a_library_lists_files_in_every_folder()
    {
        using var library = Library();
        var (window, viewModel) = Show(new FakeAudioPlayer());

        await viewModel.OpenAsync([library.Path]);

        Assert.Equal("4 files, 1 unreadable", viewModel.Status);
        Assert.Equal("Test Tone", Row(viewModel, "one.mp3").Title);
        Assert.False(viewModel.IsScanning);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Leaving_out_subfolders_reloads_the_list()
    {
        using var library = Library();
        var (window, viewModel) = Show(new FakeAudioPlayer());
        await viewModel.OpenAsync([library.Path]);

        viewModel.IncludeSubfolders = false;

        await WaitFor(() => viewModel is { IsScanning: false, Status: "1 file, 1 unreadable" });
        window.Close();
    }

    [AvaloniaFact]
    public async Task Filter_also_looks_at_the_folder()
    {
        using var library = Library();
        var (window, viewModel) = Show(new FakeAudioPlayer());
        await viewModel.OpenAsync([library.Path]);

        viewModel.FilterText = "second album";

        Assert.Equal("three.ogg", Assert.Single(viewModel.Files.Cast<AudioFileRow>()).FileName);

        // The path of the library itself is the same for every file.
        viewModel.FilterText = Path.GetFileName(library.Path);
        Assert.Empty(viewModel.Files);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Enter_plays_the_selected_file_but_not_an_unreadable_one()
    {
        using var library = Library();
        var player = new FakeAudioPlayer();
        var (window, viewModel) = Show(player);
        await viewModel.OpenAsync([library.Path]);
        window.FindControl<DataGrid>("FileGrid")!.Focus();

        viewModel.SelectedFile = Row(viewModel, "broken.mp3");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.Empty(player.Calls);

        viewModel.SelectedFile = Row(viewModel, "one.mp3");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await WaitFor(() => viewModel.Player.IsPlaying);
        Assert.Equal(["play one.mp3 0"], player.Calls);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Double_click_plays_a_file_with_the_real_engine()
    {
        using var library = Library();
        await using var player = new LibVlcAudioPlayer("--aout=adummy");
        var (window, viewModel) = Show(player);
        await viewModel.OpenAsync([library.Path]);
        window.CaptureRenderedFrame();
        var row = window.GetVisualDescendants().OfType<DataGridRow>()
            .First(row => row.DataContext is AudioFileRow { FileName: "two.flac" });
        var point = row.TranslatePoint(new Point(120, 17), window)!.Value;
        var played = false;
        player.StateChanged += state => played |= state == PlaybackState.Playing;

        for (var click = 0; click < 2; click++)
        {
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
        }

        await WaitFor(() => played || viewModel.Player.HasError);
        if (!played && !OperatingSystem.IsWindows()) Assert.Skip("LibVLC is not installed");
        Assert.True(played, viewModel.Player.Error);
        Assert.Equal("Test Tone", viewModel.Player.Title);
        await player.StopAsync();
        window.Close();
    }

    private static (MainWindow Window, MainWindowViewModel ViewModel) Show(IAudioPlayer player)
    {
        var viewModel = new MainWindowViewModel(player, new TagLookup(new HttpClient(), []), new UndoStore("unused"), new FakeRecycleBin());
        var window = new MainWindow { DataContext = viewModel };
        window.Show();
        return (window, viewModel);
    }

    private static TempFolder Library()
    {
        var folder = new TempFolder();
        folder.CopyFixture("tone.mp3", "Artist/First Album/one.mp3");
        folder.CopyFixture("tone.flac", "Artist/First Album/two.flac");
        folder.CopyFixture("tone.ogg", "Artist/Second Album/three.ogg");
        File.WriteAllText(folder.File("broken.mp3"), "not audio");
        return folder;
    }

    private static AudioFileRow Row(MainWindowViewModel viewModel, string fileName) =>
        viewModel.Files.Cast<AudioFileRow>().Single(row => row.FileName == fileName);

    private static async Task WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 250 && !condition(); i++)
        {
            await Task.Delay(20);
            Dispatcher.UIThread.RunJobs();
        }

        Assert.True(condition());
    }
}
