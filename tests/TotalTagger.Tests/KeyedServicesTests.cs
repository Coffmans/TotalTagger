using System.Net;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using TagDisplay.Core;
using TagDisplay.Tests;
using TotalTagger.Lookup;
using TotalTagger.Undo;
using TotalTagger.ViewModels;
using TotalTagger.Views;

namespace TotalTagger.Tests;

/// <summary>Services that need a key, and where the keys are entered and kept.</summary>
public sealed class KeyedServicesTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly FakeServices _services = new();

    private const string Release = """
        {"id":7,"title":"The Album","year":1999,"master_id":5,"genres":["Rock","Pop"],
         "artists":[{"name":"First (2)","anv":"","join":"&"},{"name":"Second*","anv":"","join":""}],
         "images":[{"type":"secondary","uri":"https://i/2","uri150":"https://i/2s"},{"type":"primary","uri":"https://i/1","uri150":"https://i/1s"}],
         "tracklist":[
           {"position":"","type_":"heading","title":"Disc one","duration":""},
           {"position":"1-01","type_":"track","title":"Intro","duration":"0:59"},
           {"position":"1-02","type_":"track","title":"The Song","duration":"3:20","artists":[{"name":"Guest","anv":"The Guest","join":""}]},
           {"position":"2-01","type_":"track","title":"Finale","duration":"1:02:03"}]}
        """;

    [Fact]
    public async Task Discogs_finds_the_track_on_its_releases()
    {
        _services.On("/database/search", """{"results":[{"id":7,"title":"First (2) & Second* - The Album","master_id":5},{"id":8,"title":"Same","master_id":5}]}""")
            .On("/releases/7", Release).On("/masters/5", """{"year":1987}""");
        var lookup = _services.CreateLookup(http => new DiscogsSource(http, "secret"));

        var match = Assert.Single((await lookup.SearchAsync(new TrackQuery("The Song", "The Guest", "The Album", TimeSpan.FromSeconds(200)))).Matches);
        match = await lookup.CompleteAsync(match);

        Assert.Equal(Confidence.Strong, match.Confidence);
        Assert.Equal("https://i/1", Assert.Single(match.Covers).Full);
        AssertValues(match, (EditableTag.Title, "The Song"), (EditableTag.Artist, "The Guest"), (EditableTag.Album, "The Album"),
            (EditableTag.AlbumArtist, "First & Second"), (EditableTag.TrackNumber, "2"), (EditableTag.TrackTotal, "2"),
            (EditableTag.DiscNumber, "1"), (EditableTag.DiscTotal, "2"), (EditableTag.Year, "1987"), (EditableTag.Genre, "Rock"));
        Assert.DoesNotContain(_services.Requests, url => url.Contains("secret") || url.Contains("/releases/8"));
        Assert.Contains("Discogs token=secret", _services.Authorizations);
    }

    [Fact]
    public async Task Discogs_returns_albums_with_all_tracks()
    {
        _services.On("/database/search", """{"results":[{"id":7,"title":"First (2) - The Album","master_id":0}]}""")
            .On("/releases/7", Release.Replace("\"master_id\":5", "\"master_id\":null").Replace("1-01", "A1"));
        var source = new DiscogsSource(new HttpClient(_services), "secret");

        var album = Assert.Single(await source.SearchAlbumsAsync(new AlbumQuery("The Album", "First", 3), default));
        var tracks = await source.GetAlbumAsync(album.Id, default);

        Assert.Equal(("The Album", "First"), (album.Title, album.Artist));

        // On vinyl the tracks are counted, and the disc is unknown.
        Assert.Equal([("1", "", "1999"), ("2", "", "1999"), ("3", "", "1999")],
            tracks.Select(track => (track[EditableTag.TrackNumber], track[EditableTag.DiscNumber], track[EditableTag.Year])));
        Assert.Equal(new TimeSpan(1, 2, 3), tracks[2].Duration);
        Assert.All(tracks, track => Assert.True(track.IsComplete));
    }

    [Fact]
    public async Task Last_fm_finds_a_track()
    {
        _services.On("method=track.getinfo", """
            {"track":{"name":"The Song","duration":"200000","artist":{"name":"Artist"},
             "album":{"artist":"Artist","title":"The Album","image":[{"#text":"https://f/i/u/34s/a.png","size":"small"},{"#text":"https://f/i/u/174s/a.png","size":"large"}],"@attr":{"position":"4"}},
             "toptags":{"tag":[{"name":"seen live"},{"name":"indie rock"}]}}}
            """);
        var lookup = _services.CreateLookup(http => new LastFmSource(http, "secret"));

        var match = Assert.Single((await lookup.SearchAsync(new TrackQuery("The Song", "Artist", "The Album", TimeSpan.FromSeconds(200)))).Matches);

        Assert.Equal(Confidence.Strong, match.Confidence);
        Assert.Equal(new CoverLink("https://f/i/u/174s/a.png", "https://f/i/u/a.png"), match.Covers[0]);
        AssertValues(match, (EditableTag.Title, "The Song"), (EditableTag.Artist, "Artist"), (EditableTag.Album, "The Album"),
            (EditableTag.AlbumArtist, "Artist"), (EditableTag.TrackNumber, "4"), (EditableTag.Genre, "Indie Rock"));
    }

    [Fact]
    public async Task Last_fm_copes_with_a_single_track_no_tags_and_no_cover()
    {
        _services.On("method=album.getinfo", """
            {"album":{"name":"Single","artist":"Artist","tags":"","image":[{"#text":"https://f/i/u/174s/2a96cbd8b46e442fc41c2b86b821562f.png","size":"large"}],
             "tracks":{"track":{"name":"Only","duration":null,"artist":{"name":"Artist"},"@attr":{"rank":1}}}}}
            """);

        var track = Assert.Single(await new LastFmSource(new HttpClient(_services), "secret").GetAlbumAsync("Artist\nSingle", default));

        Assert.Equal(("Only", "1", ""), (track[EditableTag.Title], track[EditableTag.TrackNumber], track[EditableTag.Genre]));
        Assert.Empty(track.Covers);
    }

    [Fact]
    public async Task Last_fm_not_knowing_a_track_is_no_problem()
    {
        _services.On("method=track.getinfo", """{"error":6,"message":"Track not found"}""", HttpStatusCode.NotFound);
        var result = await _services.CreateLookup(http => new LastFmSource(http, "secret")).SearchAsync(new TrackQuery("Nothing", "Nobody"));

        Assert.Empty(result.Matches);
        Assert.Empty(result.Problems);
    }

    [Fact]
    public async Task A_rejected_key_is_reported_without_showing_it()
    {
        _services.On("api.discogs.com", HttpStatusCode.Unauthorized)
            .On("ws.audioscrobbler.com", """{"error":10,"message":"Invalid API key"}""", HttpStatusCode.Forbidden)
            .On("api.acoustid.org", """{"status":"error","error":{"code":4,"message":"invalid API key"}}""", HttpStatusCode.BadRequest);
        var http = new HttpClient(_services);

        foreach (var service in new IKeyedService[] { new DiscogsSource(http, "secret"), new LastFmSource(http, "secret"), CreateRecognizer(http) })
        {
            var exception = await Assert.ThrowsAsync<LookupException>(() => service.CheckKeyAsync(default));
            Assert.True(exception.IsKeyRejected);
            Assert.DoesNotContain("secret", exception.ToString());
        }
    }

    [Fact]
    public async Task A_song_without_tags_is_recognized_by_its_sound()
    {
        AnswerRecognition();
        var http = new HttpClient(_services);
        var file = new AudioFileSummary { Path = _folder.File("track.mp3"), Duration = TimeSpan.FromSeconds(200) };

        var match = (await CreateRecognizer(http).RecognizeAsync(file, default))[0];
        Assert.Equal(("The Song", "Artist", "The Album", "4"),
            (match[EditableTag.Title], match[EditableTag.Artist], match[EditableTag.Album], match[EditableTag.TrackNumber]));
        Assert.Equal(Confidence.Possible, match.Confidence); // Nothing says which album this file is from.
        Assert.Contains(_services.Requests, url => url.Contains("fingerprint=AQAB+/=") && url.Contains("duration=200"));

        // With the right album in the tags it is certain, unless they name another song.
        match = (await CreateRecognizer(http).RecognizeAsync(file with { Album = "The Album" }, default))[0];
        Assert.Equal(Confidence.Strong, match.Confidence);
        match = (await CreateRecognizer(http).RecognizeAsync(file with { Album = "The Album", Title = "Something else" }, default))[0];
        Assert.Equal(Confidence.Possible, match.Confidence);
    }

    [Fact]
    public async Task A_batch_listens_only_to_files_that_nothing_else_finds()
    {
        AnswerRecognition();
        var http = new HttpClient(_services);
        var musicBrainz = new FakeSource("MusicBrainz") { Tracks = [FakeSource.CreateMatch("Known", "Artist", "Known album", 1, 200)] };
        var batch = new TagLookup(http, [musicBrainz], CreateRecognizer(http)).CreateBatch();
        var found = new List<FileMatch>();

        await foreach (var answer in batch.SearchAsync(
        [
            new AudioFileSummary { Path = _folder.File("a/x.mp3"), Title = "Known", Artist = "Artist", Duration = TimeSpan.FromSeconds(200) },
            new AudioFileSummary { Path = _folder.File("b/track 17.mp3"), Duration = TimeSpan.FromSeconds(200) },
        ]))
        {
            Assert.Empty(answer.Problems);
            found.AddRange(answer.Files);
        }

        Assert.Equal(["Known", "The Song"], found.Select(file => file.Match?[EditableTag.Title]));
        Assert.Single(_services.Requests, url => url.Contains("acoustid"));
    }

    [Fact]
    public async Task A_missing_program_and_a_short_file_are_explained()
    {
        var path = _folder.CopyFixture("tone.mp3");
        var missing = await Assert.ThrowsAsync<LookupException>(() => Fpcalc.CreateAsync(_folder.File("nothing"), path, default));
        Assert.Contains("fpcalc", missing.Message);

        var lookup = new TagLookup(new HttpClient(_services), []);
        Assert.Contains("Settings", (await Assert.ThrowsAsync<LookupException>(() => lookup.RecognizeAsync(AudioFileReader.ReadSummary(path)))).Message);
    }

    [AvaloniaFact]
    public async Task Identifying_by_sound_selects_what_was_heard()
    {
        AnswerRecognition();
        var http = new HttpClient(_services);
        var lookup = new TagLookup(http, [new MusicBrainzSource(http)], CreateRecognizer(http));
        var details = AudioFileReader.ReadDetails(_folder.CopyFixture("tone.mp3"));
        using var viewModel = new LookupWindowViewModel(details, lookup, _ => Task.CompletedTask);

        await viewModel.RecognizeCommand.ExecuteAsync(null);

        Assert.Equal("This sounds like Artist – The Song.", viewModel.Status);
        Assert.Equal("The Song", viewModel.SelectedMatch?.Match[EditableTag.Title]);
    }

    [AvaloniaFact]
    public async Task Settings_save_only_keys_that_are_accepted()
    {
        _services.On("api.discogs.com", HttpStatusCode.Unauthorized).On("ws.audioscrobbler.com", """{"artist":{}}""");
        ServiceKeys? saved = null;
        using var viewModel = new SettingsWindowViewModel(new ServiceKeys(), Create, (keys, _) => saved = keys);
        var window = new SettingsWindow { DataContext = viewModel };
        window.Show();
        Assert.All(new[] { viewModel.Discogs, viewModel.LastFm, viewModel.AcoustId }, key => Assert.Equal("", key));

        window.FindControl<TextBox>("DiscogsBox")!.Text = "wrong";
        viewModel.LastFm = " right ";
        await viewModel.SaveCommand.ExecuteAsync(null);
        Assert.Null(saved);
        Assert.StartsWith("Discogs does not accept this key.", viewModel.Problems);
        Assert.True(window.IsVisible);

        viewModel.Discogs = "";
        await viewModel.SaveCommand.ExecuteAsync(null);
        Assert.Equal(("", "right", ""), (saved?.Discogs, saved?.LastFm, saved?.AcoustId));
        Assert.False(window.IsVisible);

        TagLookup Create(ServiceKeys keys)
        {
            var http = new HttpClient(_services);
            List<ILookupSource> sources = [];
            if (keys.Discogs.Length > 0) sources.Add(new DiscogsSource(http, keys.Discogs));
            if (keys.LastFm.Length > 0) sources.Add(new LastFmSource(http, keys.LastFm));
            return new TagLookup(http, sources);
        }
    }

    [Fact]
    public void Keys_are_stored_encrypted_or_not_at_all()
    {
        var path = _folder.File("settings/keys.dat");
        var store = new KeyStore(path);
        Assert.Equal("", store.Load().Discogs);

        store.Save(new ServiceKeys { Discogs = "secret-1", AcoustId = "secret-2" });

        if (OperatingSystem.IsWindows())
        {
            Assert.DoesNotContain("secret", System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(path)));
            var keys = new KeyStore(path).Load();
            Assert.Equal(("secret-1", "", "secret-2"), (keys.Discogs, keys.LastFm, keys.AcoustId));

            File.WriteAllText(path, "damaged");
            Assert.Equal("", store.Load().Discogs);
        }
        else
        {
            Assert.False(File.Exists(path));
        }

        Assert.DoesNotContain("secret", new ServiceKeys { Discogs = "secret" }.ToString());
    }

    public void Dispose() => _folder.Dispose();

    private void AnswerRecognition() => _services
        .On("api.acoustid.org", """
            {"status":"ok","results":[{"score":0.5,"recordings":[{"id":"unlikely"}]},{"score":0.97,"recordings":[{"id":"rec-1"}]}]}
            """)
        .On("/recording/rec-1", """
            {"id":"rec-1","title":"The Song","length":200000,"artist-credit":[{"name":"Artist"}],
             "releases":[{"id":"rel-1","title":"The Album","status":"Official","artist-credit":[{"name":"Artist"}],
               "media":[{"position":1,"track-count":9,"track-offset":3}]}]}
            """);

    private static AudioRecognizer CreateRecognizer(HttpClient http) => new(
        http, "secret", new MusicBrainzSource(http), (_, _) => Task.FromResult(new AudioPrint(200, "AQAB+/=")));

    private static void AssertValues(Match match, params (EditableTag Tag, string Value)[] expected) =>
        Assert.Equal(expected.Order(), match.Values.Select(pair => (pair.Key, pair.Value)).Order());
}
