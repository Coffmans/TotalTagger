using TagDisplay.Core;
using TotalTagger.Lookup;

namespace TotalTagger.Tests;

public class BatchLookupTests
{
    [Fact]
    public async Task Files_of_an_album_get_the_same_release_in_two_requests()
    {
        var source = new FakeSource("A") { Albums = { ["1"] = Album("Tones", "One", "Two", "Three") } };

        var found = await SearchAsync([source], File("One", "Tones"), File("Two", "Tones"));

        Assert.All(found, item => Assert.Equal(Confidence.Strong, item.Match!.Confidence));
        Assert.Equal(["1", "2"], found.Select(item => item.Match![EditableTag.TrackNumber]));
        Assert.Equal(["albums Tones", "album 1"], source.Calls);
    }

    [Fact]
    public async Task Next_service_is_asked_only_without_a_strong_match()
    {
        var first = new FakeSource("A") { Albums = { ["1"] = Album("Tones", "One") } };
        var second = new FakeSource("B") { Albums = { ["2"] = Album("Noises", "Bang") } };

        var found = await SearchAsync([first, second], File("One", "Tones"), File("Bang", "Noises"));

        Assert.Equal(["A", "B"], found.Select(item => item.Match!.Source));
        Assert.DoesNotContain("albums Tones", second.Calls);
    }

    [Fact]
    public async Task Untagged_folder_with_every_track_of_an_album_is_a_strong_match()
    {
        var source = new FakeSource("A") { Albums = { ["1"] = Album("Tones", "One", "Two", "Three") } };
        AudioFileSummary[] files = [.. new[] { "01 One", "02 Two", "03 Three" }.Select(name => new AudioFileSummary
        {
            Path = $"/music/Artist - Tones (1997)/{name}.mp3", Artist = "Artist", Duration = TimeSpan.FromSeconds(100),
        })];

        var whole = await SearchAsync([source], files);
        var part = await SearchAsync([source], files[..2]);

        Assert.All(whole, item => Assert.Equal(Confidence.Strong, item.Match!.Confidence));
        Assert.Contains("albums Tones", source.Calls);
        Assert.DoesNotContain(part, item => item.Match?.Confidence == Confidence.Strong);
    }

    [Fact]
    public async Task Two_files_that_are_the_same_track_need_review()
    {
        var source = new FakeSource("A") { Albums = { ["1"] = Album("Tones", "One", "Two") } };

        var found = await SearchAsync([source], File("One", "Tones"), File("One", "Tones", "copy"), File("Two", "Tones"));

        Assert.Equal([Confidence.Possible, Confidence.Possible, Confidence.Strong], found.Select(item => item.Match!.Confidence));
    }

    [Fact]
    public async Task Tracks_with_the_same_name_need_review()
    {
        var source = new FakeSource("A") { Albums = { ["1"] = Album("Tones", "Untitled", "Untitled") } };

        var found = await SearchAsync([source], File("Untitled", "Tones"));

        Assert.Equal(Confidence.Possible, Assert.Single(found).Match!.Confidence);
    }

    [Fact]
    public async Task Stray_file_is_looked_up_on_its_own()
    {
        var source = new FakeSource("A") { Albums = { ["1"] = Album("Tones", "One", "Two") }, Tracks = [.. Album("Else", "Stray")] };

        var found = await SearchAsync([source], File("One", "Tones"), File("Stray", "Tones"), File("Unknown", "Tones"));

        Assert.Equal([Confidence.Strong, Confidence.Possible, null], found.Select(item => item.Match?.Confidence));
        Assert.Equal("Else", found[1].Match![EditableTag.Album]);
    }

    [Fact]
    public async Task A_service_that_keeps_failing_is_skipped()
    {
        var broken = new FakeSource("A") { IsBroken = true };
        var good = new FakeSource("B") { Albums = { ["1"] = Album("Tones", "One") } };
        var answers = new List<BatchAnswer>();

        await foreach (var answer in new BatchLookup([broken, good]).SearchAsync(
            Enumerable.Range(0, 6).Select(i => File("One", "Tones") with { Path = $"/music/{i}/One.mp3" }))) answers.Add(answer);

        Assert.All(answers, answer => Assert.Equal("B", answer.Files[0].Match!.Source));
        Assert.Equal(3, broken.Calls.Count);
        Assert.StartsWith("A kept failing", answers[2].Problems[0]);
    }

    [Fact]
    public async Task Real_formats_of_an_album_are_understood()
    {
        var services = new FakeServices()
            .On("musicbrainz.org/ws/2/release?", """
                {"releases":[{"id":"late","title":"Tones","status":"Official","date":"2020","track-count":2,"artist-credit":[{"name":"Artist"}]},
                 {"id":"early","title":"Tones","status":"Official","date":"1997-09-22","track-count":2,"artist-credit":[{"name":"Artist"}]}]}
                """)
            .On("musicbrainz.org/ws/2/release/early", """
                {"id":"early","title":"Tones","date":"1997-09-22","artist-credit":[{"name":"Artist","joinphrase":""}],
                 "release-group":{"id":"g","first-release-date":"1997-09-22","genres":[{"name":"electronic","count":3}]},"genres":[],
                 "media":[{"position":1,"track-count":1,"tracks":[{"position":1,"number":"A1","title":"One","length":null,
                    "artist-credit":[{"name":"Artist","joinphrase":" feat. "},{"name":"Guest","joinphrase":""}],"recording":{"length":100000,"isrcs":["GBBTF9700093"]}}]},
                  {"position":2,"track-count":1,"tracks":[{"position":1,"title":"Two","length":100000,"artist-credit":[{"name":"Artist"}]}]}]}
                """)
            .On("deezer.com/search/album", """{"data":[{"id":7,"title":"Tones","nb_tracks":2,"artist":{"name":"Artist"}}]}""")
            .On("deezer.com/album/7/tracks", """
                {"data":[{"id":1,"title":"One","duration":100,"track_position":1,"disk_number":1,"isrc":"GBBTF9700093","artist":{"name":"Artist"}},
                 {"id":2,"title":"Two","duration":100,"track_position":1,"disk_number":2,"artist":{"name":"Artist"}}]}
                """)
            .On("deezer.com/album/7", """{"id":7,"title":"Tones","artist":{"name":"Artist"},"genres":{"data":[{"name":"Pop"}]},"cover_medium":"https://x/s","cover_xl":"https://x/l"}""")
            .On("itunes.apple.com/search", """{"results":[{"wrapperType":"collection","collectionId":9,"collectionName":"Tones","artistName":"Artist","trackCount":2}]}""")
            .On("itunes.apple.com/lookup", """
                {"results":[{"wrapperType":"collection","collectionId":9},
                 {"kind":"song","trackId":1,"trackName":"One","artistName":"Artist","collectionName":"Tones","trackNumber":1,"trackCount":1,
                  "discNumber":1,"discCount":2,"primaryGenreName":"Electronic","releaseDate":"1997-09-22T07:00:00Z","trackTimeMillis":100000}]}
                """);
        var http = new HttpClient(services);
        foreach (var source in new ILookupSource[] { new MusicBrainzSource(http), new DeezerSource(http), new ITunesSource(http) })
        {
            var match = (await SearchAsync([source], File("One", "Tones")))[0].Match!;

            Assert.Equal(Confidence.Strong, match.Confidence);
            Assert.True(match.IsComplete);
            Assert.Equal(("1", "1", "1", "2"), (match[EditableTag.TrackNumber], match[EditableTag.TrackTotal], match[EditableTag.DiscNumber], match[EditableTag.DiscTotal]));
            Assert.Equal("Artist", match[EditableTag.AlbumArtist]);
            Assert.Equal(source.Name == "Deezer" ? "" : "1997", match[EditableTag.Year]);
        }

        Assert.Contains(services.Requests, url => url.Contains("/release/early"));
    }

    private static async Task<List<FileMatch>> SearchAsync(ILookupSource[] sources, params AudioFileSummary[] files)
    {
        var found = new List<FileMatch>();
        await foreach (var answer in new BatchLookup(sources).SearchAsync(files)) found.AddRange(answer.Files);
        return found;
    }

    private static AudioFileSummary File(string title, string album, string name = "") => new()
    {
        Path = $"/music/{album}/{title}{name}.mp3", Title = title, Artist = "Artist", Album = album, Duration = TimeSpan.FromSeconds(100),
    };

    internal static List<Match> Album(string album, params string[] titles) =>
        [.. titles.Select((title, index) => FakeSource.CreateMatch(title, "Artist", album, index + 1, 100))];
}

/// <summary>A service that knows a few albums and tracks.</summary>
internal sealed class FakeSource(string name) : ILookupSource
{
    public string Name => name;
    public Dictionary<string, List<Match>> Albums { get; } = [];
    public List<Match> Tracks { get; init; } = [];
    public bool IsBroken { get; init; }
    public List<string> Calls { get; } = [];
    public Func<CancellationToken, Task>? Delay { get; init; }

    public static Match CreateMatch(string title, string artist, string album, int number, double seconds) => new()
    {
        Source = "",
        Id = title,
        Duration = TimeSpan.FromSeconds(seconds),
        IsComplete = true,
        Values = new Dictionary<EditableTag, string>
        {
            [EditableTag.Title] = title, [EditableTag.Artist] = artist, [EditableTag.Album] = album, [EditableTag.TrackNumber] = $"{number}",
        },
    };

    public async Task<IReadOnlyList<Match>> SearchAsync(TrackQuery query, CancellationToken cancellationToken)
    {
        await CallAsync($"tracks {query.Title}", cancellationToken);
        return [.. Tracks.Select(track => track with { Source = name })];
    }

    public Task<Match> CompleteAsync(Match match, CancellationToken cancellationToken) => Task.FromResult(match);

    public async Task<IReadOnlyList<AlbumHit>> SearchAlbumsAsync(AlbumQuery query, CancellationToken cancellationToken)
    {
        await CallAsync($"albums {query.Title}", cancellationToken);
        return [.. Albums.Select(album => new AlbumHit(album.Key, album.Value[0][EditableTag.Album], album.Value[0][EditableTag.Artist], album.Value.Count))];
    }

    public async Task<IReadOnlyList<Match>> GetAlbumAsync(string id, CancellationToken cancellationToken)
    {
        await CallAsync($"album {id}", cancellationToken);
        return [.. Albums[id].Select(track => track with { Source = name })];
    }

    private async Task CallAsync(string call, CancellationToken cancellationToken)
    {
        Calls.Add(call);
        if (Delay is not null) await Delay(cancellationToken);
        if (IsBroken) throw new LookupException($"{name} is broken.");
    }
}
