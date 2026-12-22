using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using TagDisplay.Core;
using TagDisplay.Tests;
using TotalTagger.Lookup;
using TotalTagger.Undo;
using TotalTagger.ViewModels;
using TotalTagger.Views;

namespace TotalTagger.Tests;

public sealed class LookupWindowTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly FakeAudioPlayer _player = new();
    private readonly FakeServices _services = new FakeServices()
        .On("/track/11", LookupTests.DeezerTrack)
        .On("/album/22", LookupTests.DeezerAlbum);

    [AvaloniaFact]
    public async Task Strong_match_is_saved_with_only_the_chosen_tags()
    {
        _services.On("/search", LookupTests.DeezerSearch);
        var (main, row) = await OpenAsync();
        var before = AudioFileReader.ReadDetails(row.Path);
        using var lookup = await main.LookUpAsync(row);
        (lookup.Title, lookup.Artist, lookup.Album) = ("Test Tone", "AC/DC", "Tones");

        await SearchAsync(lookup);
        Assert.Equal(Confidence.Strong, lookup.SelectedMatch!.Match.Confidence);
        Assert.False(Field(lookup, EditableTag.Genre).IsChosen && before.Editable[EditableTag.Genre].Length > 0);
        Field(lookup, EditableTag.Title).IsChosen = false;
        var saved = false;
        lookup.Saved += () => saved = true;
        await lookup.SaveCommand.ExecuteAsync(null);

        Assert.Null(lookup.Error);
        Assert.True(saved);
        var after = AudioFileReader.ReadDetails(row.Path);
        Assert.Equal(before.Editable[EditableTag.Title], after.Editable[EditableTag.Title]);
        Assert.Equal("AC/DC", after.Editable[EditableTag.Artist]);
        Assert.Equal("4", after.Editable[EditableTag.TrackNumber].TrimStart('0'));
        Assert.Equal(before.Artwork.Count, after.Artwork.Count);
        Assert.Equal(("AC/DC", "Tones"), (row.Artist, row.Album));

        // The file now says "04", which is the same track.
        using var again = await main.LookUpAsync(row);
        await SearchAsync(again);
        Assert.False(Field(again, EditableTag.TrackNumber).IsDifferent);
    }

    [AvaloniaFact]
    public async Task Matches_appear_before_a_slow_service_answers_and_keep_the_selection()
    {
        var slow = new SlowSource();
        _services.On("/search", LookupTests.DeezerSearch);
        var details = AudioFileReader.ReadDetails(TempFolder.Fixture("tone.mp3"));
        using var lookup = new LookupWindowViewModel(
            details, _services.CreateLookup(_ => slow, http => new DeezerSource(http)), _ => Task.CompletedTask)
        {
            Title = "Test Tone", Artist = "AC/DC", Album = "Tones",
        };

        var search = lookup.SearchCommand.ExecuteAsync(null);
        await WaitFor(() => lookup.Matches.Count == 1);
        var chosen = lookup.SelectedMatch = lookup.Matches[0];
        slow.Answer.SetResult([new Match { Source = "Slow", Id = "1", Duration = details.Summary.Duration, Values = new Dictionary<EditableTag, string>
        {
            [EditableTag.Title] = "Test Tone", [EditableTag.Artist] = "AC/DC", [EditableTag.Album] = "Tones",
        } }]);
        await search;

        Assert.Equal(["Slow", "Deezer"], lookup.Matches.Select(match => match.Source));
        Assert.Same(chosen, lookup.SelectedMatch);
    }

    [AvaloniaFact]
    public async Task Weaker_match_chooses_nothing()
    {
        _services.On("/search", LookupTests.DeezerSearch);
        var (main, row) = await OpenAsync();
        using var lookup = await main.LookUpAsync(row);
        (lookup.Title, lookup.Artist, lookup.Album) = ("Test Tone", "", "");

        await SearchAsync(lookup);

        Assert.Equal(Confidence.Possible, lookup.SelectedMatch!.Match.Confidence);
        Assert.DoesNotContain(lookup.Comparison!.Fields, field => field.IsChosen);
        Assert.False(lookup.SaveCommand.CanExecute(null));

        lookup.Comparison!.ChooseAllCommand.Execute(null);
        Assert.True(lookup.SaveCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task Cover_that_cannot_be_downloaded_saves_nothing()
    {
        _services.On("/search", LookupTests.DeezerSearch)
            .On("/small.png", AudioFileReader.ReadCover(TempFolder.Fixture("tone.mp3"))!);
        var (main, row) = await OpenAsync();
        var before = File.ReadAllBytes(row.Path);
        using var lookup = await main.LookUpAsync(row);
        (lookup.Title, lookup.Artist) = ("Test Tone", "AC/DC");
        await SearchAsync(lookup);
        await WaitFor(() => lookup.Comparison!.NewCover is not null);

        // The file has a cover already, so replacing it is up to the user.
        Assert.False(lookup.Comparison!.UseCover);
        lookup.Comparison!.UseCover = true;
        await lookup.SaveCommand.ExecuteAsync(null);

        Assert.StartsWith("The cover could not be downloaded", lookup.Error);
        Assert.Equal(before, File.ReadAllBytes(row.Path));
    }

    [AvaloniaFact]
    public async Task Cover_is_replaced_when_chosen()
    {
        var large = AudioFileReader.ReadCover(TempFolder.Fixture("tone.mp3"))!.Append((byte)0).ToArray();
        _services.On("/search", LookupTests.DeezerSearch).On("/small.png", large).On("/large.png", large);
        var (main, row) = await OpenAsync();
        using var lookup = await main.LookUpAsync(row);
        (lookup.Title, lookup.Artist) = ("Test Tone", "AC/DC");
        await SearchAsync(lookup);

        lookup.Comparison!.ChooseNoneCommand.Execute(null);
        lookup.Comparison!.UseCover = true;
        await lookup.SaveCommand.ExecuteAsync(null);

        Assert.Null(lookup.Error);
        Assert.Equal(large, AudioFileReader.ReadCover(row.Path));
        Assert.Equal("Test Tone", row.Title);
    }

    [AvaloniaFact]
    public async Task Shortcut_opens_the_window_which_searches_at_once_and_escape_closes_it()
    {
        _services.On("/search", LookupTests.DeezerSearch);
        var (main, row) = await OpenAsync();
        var window = new MainWindow { DataContext = main };
        window.Show();

        window.KeyPressQwerty(PhysicalKey.L, RawInputModifiers.Control);
        await WaitFor(() => window.OwnedWindows.Count == 1);
        var dialog = Assert.IsType<LookupWindow>(window.OwnedWindows[0]);
        var lookup = Assert.IsType<LookupWindowViewModel>(dialog.DataContext);
        await WaitFor(() => lookup.Matches.Count == 1 && !lookup.IsLoading);
        Assert.Equal(1, dialog.FindControl<ListBox>("MatchList")!.ItemCount);

        dialog.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        await WaitFor(() => window.OwnedWindows.Count == 0);
        window.Close();
    }

    public void Dispose() => _folder.Dispose();

    private async Task<(MainWindowViewModel, AudioFileRow)> OpenAsync()
    {
        var main = new MainWindowViewModel(_player, _services.CreateLookup(http => new DeezerSource(http)), new UndoStore(_folder.File("undo/x")), new FakeRecycleBin());
        await main.OpenAsync([_folder.CopyFixture("tone.mp3")]);
        var row = main.Files.Cast<AudioFileRow>().Single();
        main.SelectedFile = row;
        return (main, row);
    }

    private static async Task SearchAsync(LookupWindowViewModel lookup)
    {
        await lookup.SearchCommand.ExecuteAsync(null);
        await WaitFor(() => lookup is { HasSelection: true, IsLoading: false });
    }

    private static FieldChoice Field(LookupWindowViewModel lookup, EditableTag tag) => lookup.Comparison!.Fields.Single(field => field.Tag == tag);

    private static async Task WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 250 && !condition(); i++)
        {
            await Task.Delay(20);
            Dispatcher.UIThread.RunJobs();
        }

        Assert.True(condition());
    }

    private sealed class SlowSource : ILookupSource
    {
        public TaskCompletionSource<IReadOnlyList<Match>> Answer { get; } = new();
        public string Name => "Slow";
        public Task<IReadOnlyList<Match>> SearchAsync(TrackQuery query, CancellationToken cancellationToken) => Answer.Task;
        public Task<Match> CompleteAsync(Match match, CancellationToken cancellationToken) => Task.FromResult(match);
        public Task<IReadOnlyList<AlbumHit>> SearchAlbumsAsync(AlbumQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<Match>> GetAlbumAsync(string id, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
