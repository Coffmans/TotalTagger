using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TagDisplay.Core;
using TagDisplay.Tests;
using TotalTagger.Lookup;
using TotalTagger.Undo;
using TotalTagger.ViewModels;
using TotalTagger.Views;

namespace TotalTagger.Tests;

/// <summary>Duplicates, missing tags, and removing tags.</summary>
public sealed class CleanupTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly TempFolder _undoFolder = new();
    private readonly FakeRecycleBin _bin = new();
    private readonly FakeAudioPlayer _player = new();

    [Fact]
    public async Task Copies_are_found_whatever_their_tags_say()
    {
        var copy = Copy("tone.mp3", "a (1).mp3", title: "One");
        var original = Copy("tone.mp3", "longer name.mp3", title: "Something else");
        Copy("tone.flac", "other.flac", title: "Other");

        var group = Assert.Single(await FindAsync());

        Assert.True(group.IsSameAudio);
        Assert.Equal([original, copy], group.Files.Select(file => file.Path));
    }

    [Fact]
    public async Task The_same_song_in_other_formats_is_listed_with_the_best_first()
    {
        Copy("tone.mp3", "a.mp3", title: "Song (Remastered)");
        var best = Copy("tone.flac", "b.flac", title: "song");
        Copy("tone.mp3", "c.mp3", title: "Song"); // Also a copy of the first.

        var group = Assert.Single(await FindAsync());

        Assert.False(group.IsSameAudio);
        Assert.Equal(3, group.Files.Count);
        Assert.Equal(best, group.Files[0].Path);
    }

    [Fact]
    public async Task Another_length_or_artist_or_no_title_is_not_a_duplicate()
    {
        AudioFileSummary File(string path, string title, string artist, double seconds) =>
            new() { Path = path, Title = title, Artist = artist, Duration = TimeSpan.FromSeconds(seconds) };

        Assert.Empty(await DuplicateFinder.FindAsync(
        [
            File("1", "Song", "Artist", 200), File("2", "Song", "Artist", 260), File("3", "Song", "Other", 201),
            File("4", "", "Artist", 200), File("5", "", "Artist", 201),
        ], cancellationToken: TestContext.Current.CancellationToken));
    }

    [AvaloniaFact]
    public async Task Checked_duplicates_go_to_the_recycle_bin_but_never_all_of_them()
    {
        foreach (var name in new[] { "one.mp3", "two.mp3", "three.mp3" }) Copy("tone.mp3", name, title: "Song");
        var main = await OpenAsync();
        using var duplicates = main.FindDuplicates();
        var window = new DuplicatesWindow { DataContext = duplicates };
        window.Show();
        await WaitFor(() => duplicates.Groups.Count == 1 && !duplicates.IsSearching);
        Assert.Equal(3, window.GetVisualDescendants().OfType<CheckBox>().Count());

        var group = duplicates.Groups[0];
        foreach (var file in group.Files) file.IsChecked = true;
        Assert.True(group.IsNothingLeft);
        Assert.False(duplicates.RecycleCommand.CanExecute(null));

        group.KeepBestCommand.Execute(null);
        Assert.Equal("Move 2 files to Recycle Bin", duplicates.RecycleText);
        var (kept, removed, locked) = (group.Files[0], group.Files[1], group.Files[2]);
        await duplicates.PlayCommand.ExecuteAsync(removed);
        _bin.Locked = locked.File.Path;
        await duplicates.RecycleCommand.ExecuteAsync(null);

        Assert.Equal([removed.File.Path], _bin.Paths);
        Assert.Contains("stop", _player.Calls);
        Assert.Null(main.Player.File);
        Assert.Equal($"{locked.File.FileName}: In use", duplicates.Problems);
        Assert.Equal([kept, locked], group.Files);
        Assert.Equal(2, main.Files.Cast<AudioFileRow>().Count());

        _bin.Locked = null;
        await duplicates.RecycleCommand.ExecuteAsync(null);
        Assert.Empty(duplicates.Groups);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Files_with_missing_tags_can_be_shown_and_leave_the_list_once_fixed()
    {
        Copy("tone.mp3", "full.mp3", title: "Full", album: "Album", cover: true);
        Copy("tone.mp3", "bare.mp3", title: "", album: "", cover: false);
        var main = await OpenAsync();
        var window = new MainWindow { DataContext = main };
        window.Show();
        var show = window.FindControl<ComboBox>("ShowBox")!;

        foreach (var filter in new[] { ListFilter.NoAlbum, ListFilter.NoTitleOrArtist, ListFilter.NoCover })
        {
            show.SelectedIndex = (int)filter;
            Assert.Equal(filter, main.Show);
            await WaitFor(() => !main.IsScanning && Shown(main) is ["bare.mp3"]);
        }

        Assert.Equal("2 files. 1 without a cover.", main.Status);

        // Opening the folder again checks the covers again.
        await main.OpenAsync([_folder.Path]);
        Assert.Equal(["bare.mp3"], Shown(main));

        var bare = main.Files.Cast<AudioFileRow>().Single();
        bare.Update(TagWriter.Save(AudioFileReader.ReadDetails(bare.Path), new TagEdits { Cover = new CoverEdit(Cover) }));
        await main.RefreshListAsync();
        Assert.Empty(Shown(main));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Removed_tags_come_back_exactly_after_a_restart()
    {
        string[] names = ["tone.mp3", "tone.flac", "tone.ogg", "tone.m4a", "cart.wav"];
        foreach (var name in names) Copy(name, name, title: "Title", album: "Album", cover: true);
        var before = names.ToDictionary(name => name, name => File.ReadAllBytes(_folder.File(name)));
        var main = await OpenAsync();
        var remove = main.RemoveTags([.. main.Files.Cast<AudioFileRow>()]);
        var window = new RemoveTagsWindow { DataContext = remove };
        window.Show();
        Assert.Equal("Remove every tag and picture from 5 files?", remove.Question);

        await remove.RemoveCommand.ExecuteAsync(null);

        Assert.Equal(("Removed the tags from 5 files.", ""), (remove.Status, remove.Problems));
        Assert.Single(AudioFileReader.ReadDetails(_folder.File("cart.wav")).CartFields, field => field.Value == "Cart title");
        Assert.All(main.Files.Cast<AudioFileRow>(),
            row => Assert.Equal((row.FileName == "cart.wav" ? "Cart title" : "", false), (row.Title, row.HasCover)));
        Assert.All(names, name => Assert.Null(AudioFileReader.ReadCover(_folder.File(name))));
        Assert.All(Directory.GetFiles(_undoFolder.Path, "*.patch", SearchOption.AllDirectories),
            patch => Assert.InRange(new FileInfo(patch).Length, 1, 40_000));
        window.Close();

        var restarted = await OpenAsync();
        var undo = restarted.ShowUndo();
        undo.SelectedItem = Assert.Single(undo.Items);
        await undo.UndoCommand.ExecuteAsync(null);

        Assert.Equal(("5 files have the old tags again.", ""), (undo.Status, undo.Problems));
        Assert.All(names, name => Assert.Equal(before[name], File.ReadAllBytes(_folder.File(name))));
        Assert.All(restarted.Files.Cast<AudioFileRow>(), row => Assert.Equal("Title", row.Title));
    }

    [AvaloniaFact]
    public async Task Removed_tags_stay_away_from_a_file_that_was_changed_since()
    {
        var path = Copy("tone.mp3", "one.mp3", title: "Old");
        var main = await OpenAsync();
        await main.RemoveTags([.. main.Files.Cast<AudioFileRow>()]).RemoveCommand.ExecuteAsync(null);
        Copy(null, "one.mp3", title: "Newer");

        var undo = main.ShowUndo();
        undo.SelectedItem = undo.Items[0];
        await undo.UndoCommand.ExecuteAsync(null);

        Assert.Equal("one.mp3: The file was changed again since.", undo.Problems);
        Assert.Equal("Newer", AudioFileReader.ReadSummary(path).Title);
    }

    [Fact]
    public void Patches_rebuild_the_other_file()
    {
        var random = new Random(1);
        var audio = new byte[300_000];
        random.NextBytes(audio);
        byte[] header = [.. audio[..700].Reverse()];
        (byte[] Source, byte[] Target, int Limit)[] cases =
        [
            (audio, [.. header, .. audio], 3000),
            ([.. header, .. audio], audio, 3000),
            (audio, [.. audio[..100_000], .. header, .. audio[100_000..], 1, 2], 6000),
            (new byte[50_000], new byte[70_000], 6000),
            ([], header, 1000),
            (audio, [], 0),
            (header, header, 1000),
        ];

        foreach (var (source, target, limit) in cases)
        {
            using var patch = new MemoryStream();
            BinaryPatch.Write(source, target, patch);
            Assert.InRange(patch.Length, 0, limit);
            patch.Position = 0;
            using var result = new MemoryStream();
            BinaryPatch.Apply(source, patch, result);
            Assert.Equal(target, result.ToArray());
        }
    }

    [Fact]
    public void The_recycle_bin_takes_files_on_windows_and_never_deletes_them_elsewhere()
    {
        var path = _folder.CopyFixture("tone.mp3", "Ünused tone.mp3");
        if (OperatingSystem.IsWindows())
        {
            new RecycleBin().Move(path);
            Assert.False(File.Exists(path));
            var bin = Path.Combine(Path.GetPathRoot(path)!, "$Recycle.Bin");
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
            var length = new FileInfo(TempFolder.Fixture("tone.mp3")).Length;
            Assert.Contains(Directory.EnumerateFiles(bin, "$R*.mp3", options), file => new FileInfo(file).Length == length);

            var used = _folder.CopyFixture("tone.mp3", "used.mp3");
            using var stream = new FileStream(used, FileMode.Open, FileAccess.Read, FileShare.Read);
            Assert.Throws<IOException>(() => new RecycleBin().Move(used));
            Assert.True(File.Exists(used));
        }
        else
        {
            Assert.Throws<IOException>(() => new RecycleBin().Move(path));
            Assert.True(File.Exists(path));
        }
    }

    public void Dispose()
    {
        _folder.Dispose();
        _undoFolder.Dispose();
    }

    private static readonly byte[] Cover = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    // Without a fixture, changes the file that is there.
    private string Copy(string? fixture, string name, string title, string album = "", bool cover = false)
    {
        var path = _folder.File(name);
        if (fixture == "cart.wav") WaveFileBuilder.Write(path, WaveFileBuilder.Cart("Cart title", "Cart artist", "1"));
        else if (fixture is not null) _folder.CopyFixture(fixture, name);
        var details = AudioFileReader.ReadDetails(path);
        TagWriter.Save(details, new TagEdits
        {
            Values = new Dictionary<EditableTag, string>
            {
                [EditableTag.Title] = title, [EditableTag.Artist] = "Artist", [EditableTag.Album] = album,
            },
            Cover = cover ? new CoverEdit(Cover) : details.Artwork.Count > 0 ? new CoverEdit(null) : null,
        });
        return path;
    }

    private Task<IReadOnlyList<DuplicateGroup>> FindAsync() => DuplicateFinder.FindAsync(
        [.. Directory.GetFiles(_folder.Path).Order().Select(AudioFileReader.ReadSummary)],
        cancellationToken: TestContext.Current.CancellationToken);

    private async Task<MainWindowViewModel> OpenAsync()
    {
        var main = new MainWindowViewModel(_player, new TagLookup(new HttpClient(), []), new UndoStore(_undoFolder.Path), _bin);
        await main.OpenAsync([_folder.Path]);
        return main;
    }

    private static List<string> Shown(MainWindowViewModel main) => [.. main.Files.Cast<AudioFileRow>().Select(row => row.FileName)];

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

internal sealed class FakeRecycleBin : IRecycleBin
{
    public List<string> Paths { get; } = [];
    public string? Locked { get; set; }

    public void Move(string path)
    {
        if (path == Locked) throw new IOException("In use");
        File.Delete(path);
        Paths.Add(path);
    }
}
