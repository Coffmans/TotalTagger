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

public sealed class BatchWindowTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly TempFolder _undoFolder = new();
    private readonly FakeSource _source = new("Fake");

    [AvaloniaFact]
    public async Task Strong_matches_are_saved_together_and_undone_after_a_restart()
    {
        var (main, rows) = await OpenAsync("One", "Two", "Three");
        _source.Albums["1"] = Album("One", "Two");
        var before = rows.Select(row => AudioFileReader.ReadDetails(row.Path)).ToList();
        using var batch = main.LookUpBatch(rows);

        await batch.SearchAsync();
        Assert.Equal(("Strong (2)", "No match (1)", "Save 2 files"), (batch.StrongText, batch.NoMatchText, batch.SaveText));
        await batch.SaveCommand.ExecuteAsync(null);

        Assert.Equal("Saved 2 files.", batch.Status);
        Assert.Equal(["One (Remastered)", "Two (Remastered)", "Three"], rows.Select(row => row.Title));
        Assert.Equal("17", Read(rows[1])[EditableTag.TrackNumber]);
        Assert.False(batch.SaveCommand.CanExecute(null));

        var (restarted, reopened) = (CreateMain(), rows[0].Path);
        await restarted.OpenAsync([_folder.Path]);
        var undo = restarted.ShowUndo();
        undo.SelectedItem = Assert.Single(undo.Items);
        await undo.UndoCommand.ExecuteAsync(null);

        Assert.Equal(("2 files have the old tags again.", ""), (undo.Status, undo.Problems));
        Assert.Empty(undo.Items);
        Assert.Empty(restarted.ShowUndo().Items);
        foreach (var (row, old) in rows.Zip(before))
        {
            var now = AudioFileReader.ReadDetails(row.Path);

            // Track 3 can come back as "03".
            Assert.Equal(old.Editable.Select(Simplify), now.Editable.Select(Simplify));
            Assert.Equal(old.Artwork.Select(item => item.Data), now.Artwork.Select(item => item.Data));
        }

        Assert.Equal("One", restarted.Files.Cast<AudioFileRow>().Single(row => row.Path == reopened).Title);
    }

    [AvaloniaFact]
    public async Task Undo_leaves_a_file_alone_that_was_changed_since()
    {
        var (main, rows) = await OpenAsync("One", "Two");
        _source.Albums["1"] = Album("One", "Two");
        using var batch = main.LookUpBatch(rows);
        await batch.SearchAsync();
        await batch.SaveCommand.ExecuteAsync(null);
        TagWriter.Save(AudioFileReader.ReadDetails(rows[0].Path), Title("Edited later"));

        var undo = main.ShowUndo();
        undo.SelectedItem = undo.Items[0];
        await undo.UndoCommand.ExecuteAsync(null);

        Assert.Equal("One.mp3: The file was changed again since.", undo.Problems);
        Assert.Equal("Edited later", Read(rows[0])[EditableTag.Title]);
        Assert.Equal("Two", rows[1].Title);
    }

    [AvaloniaFact]
    public async Task Undo_can_be_tried_again_when_a_file_was_read_only()
    {
        var (main, rows) = await OpenAsync("One", "Two");
        _source.Albums["1"] = Album("One", "Two");
        using var batch = main.LookUpBatch(rows);
        await batch.SearchAsync();
        await batch.SaveCommand.ExecuteAsync(null);
        var undo = main.ShowUndo();
        undo.SelectedItem = undo.Items[0];

        new FileInfo(rows[0].Path).IsReadOnly = true;
        await undo.UndoCommand.ExecuteAsync(null);
        Assert.Contains("read-only", undo.Problems);
        Assert.Single(undo.Items);

        new FileInfo(rows[0].Path).IsReadOnly = false;
        await undo.UndoCommand.ExecuteAsync(null);
        Assert.Equal("", undo.Problems);
        Assert.Equal(["One", "Two"], rows.Select(row => row.Title));
    }

    [Fact]
    public void Undo_restores_a_cover_and_survives_an_interrupted_save()
    {
        var path = _folder.CopyFixture("tone.mp3");
        var before = AudioFileReader.ReadDetails(path);
        var image = before.Artwork[0].Data.Append((byte)0).ToArray();
        var edits = Title("New") with { Cover = new CoverEdit(image) };
        var operation = new UndoStore(_undoFolder.Path).Begin();
        operation.Record(before, edits);
        File.AppendAllText(Directory.GetFiles(_undoFolder.Path, "files.jsonl", SearchOption.AllDirectories)[0], """{"Path":"cut off""");

        // Stopped before the file was changed: nothing to do.
        var loaded = Assert.Single(new UndoStore(_undoFolder.Path).Load());
        var file = Assert.Single(loaded.Files);
        Assert.True(loaded.CreatePlan(file, before)!.Edits.IsEmpty);

        var changed = TagWriter.Save(before, edits);
        var restored = TagWriter.Save(changed, loaded.CreatePlan(file, changed)!.Edits);
        Assert.Equal(before.Editable, restored.Editable);
        Assert.Equal(before.Artwork[0].Data, restored.Artwork[0].Data);
    }

    [AvaloniaFact]
    public async Task One_file_that_cannot_be_saved_does_not_stop_the_others()
    {
        var (main, rows) = await OpenAsync("One", "Two");
        _source.Albums["1"] = Album("One", "Two");
        using var batch = main.LookUpBatch(rows);
        await batch.SearchAsync();
        TagWriter.Save(AudioFileReader.ReadDetails(rows[0].Path), Title("Edited elsewhere"));

        await batch.SaveCommand.ExecuteAsync(null);

        Assert.Equal("Saved 1 file. 1 could not be saved.", batch.Status);
        Assert.Equal([BatchState.Failed, BatchState.Saved], batch.Items.Select(item => item.State));
        Assert.Equal("Edited elsewhere", Read(rows[0])[EditableTag.Title]);
    }

    [AvaloniaFact]
    public async Task Stopping_the_search_keeps_what_was_found()
    {
        var calls = 0;
        var source = new FakeSource("Fake") { Delay = token => ++calls > 2 ? Task.Delay(Timeout.Infinite, token) : Task.CompletedTask };
        source.Albums["1"] = Album("One");
        _folder.CopyFixture("tone.mp3", "a/One.mp3");
        _folder.CopyFixture("tone.mp3", "b/Two.mp3");
        foreach (var path in Directory.GetFiles(_folder.Path, "*.mp3", SearchOption.AllDirectories)) Tag(path);
        var main = CreateMain(source);
        await main.OpenAsync([_folder.Path]);
        using var batch = main.LookUpBatch([.. main.Files.Cast<AudioFileRow>()]);

        var search = batch.SearchAsync();
        await WaitFor(() => batch.Items[0].State == BatchState.Strong && calls > 2);
        batch.StopCommand.Execute(null);
        await search;

        Assert.Equal("Stopped after 1 of 2 files.", batch.Status);
        Assert.Equal(BatchState.Waiting, batch.Items[1].State);
        Assert.True(batch.SaveCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task Weaker_matches_need_review_and_the_filter_shows_them()
    {
        var (main, rows) = await OpenAsync("One", "Two");
        _source.Albums["1"] = Album("One");
        _source.Tracks.Add(FakeSource.CreateMatch("Two", "Artist", "Another Album", 1, rows[1].Duration.TotalSeconds));
        using var batch = main.LookUpBatch(rows);
        await batch.SearchAsync();
        batch.SelectedItem = batch.Items[1];

        batch.Filter = BatchState.Review;

        Assert.Equal("Two.mp3", Assert.Single(batch.VisibleItems).FileName);
        Assert.Same(batch.Items[1], batch.SelectedItem);
        Assert.Equal("Save 1 file", batch.SaveText);
        batch.SelectedItem!.Comparison!.ChooseAllCommand.Execute(null);
        Assert.Equal("Save 2 files", batch.SaveText);
    }

    [AvaloniaFact]
    public async Task Selecting_several_files_opens_the_batch_window()
    {
        var (main, _) = await OpenAsync("One", "Two");
        _source.Albums["1"] = Album("One", "Two");
        var window = new MainWindow { DataContext = main };
        window.Show();
        window.FindControl<DataGrid>("FileGrid")!.SelectAll();

        window.KeyPressQwerty(PhysicalKey.L, RawInputModifiers.Control);
        await WaitFor(() => window.OwnedWindows.Count == 1);
        var dialog = Assert.IsType<BatchWindow>(window.OwnedWindows[0]);
        var batch = Assert.IsType<BatchWindowViewModel>(dialog.DataContext);
        await WaitFor(() => !batch.IsBusy && batch.StrongText == "Strong (2)");
        batch.SelectedItem = batch.Items[0];
        Assert.NotNull(dialog.CaptureRenderedFrame());

        dialog.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        await WaitFor(() => window.OwnedWindows.Count == 0);
        window.Close();
    }

    public void Dispose()
    {
        _folder.Dispose();
        _undoFolder.Dispose();
    }

    private static (EditableTag, string) Simplify(KeyValuePair<EditableTag, string> tag) =>
        (tag.Key, TagEdits.IsNumber(tag.Key) ? tag.Value.TrimStart('0') : tag.Value);

    private MainWindowViewModel CreateMain(FakeSource? source = null) =>
        new(new FakeAudioPlayer(), new TagLookup(new HttpClient(new FakeServices()), [source ?? _source]), new UndoStore(_undoFolder.Path), new FakeRecycleBin());

    private async Task<(MainWindowViewModel, IReadOnlyList<AudioFileRow>)> OpenAsync(params string[] titles)
    {
        foreach (var title in titles) Tag(_folder.CopyFixture("tone.mp3", $"{title}.mp3"));
        var main = CreateMain();
        await main.OpenAsync([_folder.Path]);
        return (main, [.. titles.Select(title => main.Files.Cast<AudioFileRow>().Single(row => row.FileName == $"{title}.mp3"))]);
    }

    private static void Tag(string path) => TagWriter.Save(AudioFileReader.ReadDetails(path), new TagEdits
    {
        Values = new Dictionary<EditableTag, string>
        {
            [EditableTag.Title] = Path.GetFileNameWithoutExtension(path), [EditableTag.Artist] = "Artist", [EditableTag.Album] = "Tones",
        },
    });

    // The new titles differ from the old ones only in what the score ignores.
    private static List<Match> Album(params string[] titles)
    {
        var length = AudioFileReader.ReadSummary(TempFolder.Fixture("tone.mp3")).Duration.TotalSeconds;
        return [.. titles.Select((title, index) => FakeSource.CreateMatch($"{title} (Remastered)", "Artist", "Tones", index + 16, length))];
    }

    private static TagEdits Title(string title) => new() { Values = new Dictionary<EditableTag, string> { [EditableTag.Title] = title } };

    private static IReadOnlyDictionary<EditableTag, string> Read(AudioFileRow row) => AudioFileReader.ReadDetails(row.Path).Editable;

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
