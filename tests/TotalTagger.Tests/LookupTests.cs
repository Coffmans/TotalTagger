using System.Net;
using TagDisplay.Core;
using TotalTagger.Lookup;

namespace TotalTagger.Tests;

public class LookupTests
{
    internal const string DeezerSearch = """
        {"data":[{"id":11,"title":"Test Tone (Remastered)","duration":3,"artist":{"name":"AC/DC"},
          "album":{"id":22,"title":"Tones","cover_medium":"https://img.test/small.png","cover_xl":"https://img.test/large.png"}}],"total":1}
        """;
    internal const string DeezerTrack = """
        {"id":11,"title":"Test Tone (Remastered)","duration":3,"track_position":4,"disk_number":1,
         "isrc":"GBAYE0000001","artist":{"name":"AC/DC"},"album":{"id":22,"title":"Tones"}}
        """;
    internal const string DeezerAlbum = """
        {"id":22,"title":"Tones","artist":{"name":"AC/DC"},"genres":{"data":[{"id":1,"name":"Rock"}]}}
        """;

    private static readonly TrackQuery Yesterday = new("Yesterday", "The Beatles", "Help!", TimeSpan.FromSeconds(125));

    [Fact]
    public async Task MusicBrainz_prefers_the_original_album_and_adds_the_rest()
    {
        var services = new FakeServices()
            .On("/recording?", """
                {"recordings":[{"id":"r1","title":"Yesterday","length":125000,
                  "artist-credit":[{"name":"The Beatles","joinphrase":" & "},{"name":"Friend"}],"isrcs":["GBAYE0601477"],
                  "releases":[
                    {"id":"bootleg","title":"Help!","status":"Bootleg","date":"1965","media":[]},
                    {"id":"later","title":"Help!","status":"Official","date":"1987-04-30","release-group":{"id":"g","primary-type":"Album"}},
                    {"id":"first","title":"Help!","status":"Official","date":"1965-08-06","release-group":{"id":"g","primary-type":"Album"},
                     "media":[{"position":1,"track-count":14,"track-offset":12,"track":[{"number":"B6"}]}]}]}]}
                """)
            .On("/release/first?", """
                {"id":"first","title":"Help!","artist-credit":[{"name":"The Beatles","joinphrase":""}],"media":[{"position":1,"track-count":14}],
                 "genres":[],"release-group":{"id":"g","genres":[{"name":"pop","count":2},{"name":"folk rock","count":9}],"first-release-date":"1965-08-06"}}
                """);
        var lookup = services.CreateLookup(http => new MusicBrainzSource(http));

        var result = await lookup.SearchAsync(Yesterday);
        var match = await lookup.CompleteAsync(result.Matches[0]);

        Assert.Equal("first", match.Id);
        Assert.Equal(
            new Dictionary<EditableTag, string>
            {
                [EditableTag.Title] = "Yesterday",
                [EditableTag.Artist] = "The Beatles & Friend",
                [EditableTag.Album] = "Help!",
                [EditableTag.AlbumArtist] = "The Beatles",
                [EditableTag.TrackNumber] = "13",
                [EditableTag.TrackTotal] = "14",
                [EditableTag.DiscNumber] = "1",
                [EditableTag.DiscTotal] = "1",
                [EditableTag.Year] = "1965",
                [EditableTag.Genre] = "Folk Rock",
                [EditableTag.Isrc] = "GBAYE0601477",
            },
            match.Values);
        Assert.Contains("""recording:"Yesterday" AND artist:"The Beatles" AND release:"Help!" AND dur:[115000 TO 135000]""", services.Requests[0]);
        Assert.Equal(2, match.Covers.Count);
    }

    [Fact]
    public async Task Deezer_adds_track_and_album_details()
    {
        var services = new FakeServices().On("/search", DeezerSearch).On("/track/11", DeezerTrack).On("/album/22", DeezerAlbum);
        var lookup = services.CreateLookup(http => new DeezerSource(http));

        var result = await lookup.SearchAsync(new TrackQuery("Test Tone", "AC/DC", "Tones"));
        var match = await lookup.CompleteAsync(Assert.Single(result.Matches));

        Assert.Equal("AC/DC", match[EditableTag.Artist]);
        Assert.Equal("4", match[EditableTag.TrackNumber]);
        Assert.Equal("Rock", match[EditableTag.Genre]);
        Assert.Equal("", match[EditableTag.Year]);
        Assert.Equal(Confidence.Strong, match.Confidence);
    }

    [Fact]
    public async Task ITunes_answers_in_one_request()
    {
        var services = new FakeServices().On("/search", """
            {"resultCount":2,"results":[{"kind":"music-video","trackName":"Yesterday"},
             {"wrapperType":"track","kind":"song","trackId":5,"trackName":"Yesterday","artistName":"The Beatles","collectionName":"Help! (Remastered)",
              "trackNumber":13,"trackCount":14,"discNumber":1,"discCount":1,"primaryGenreName":"Rock","releaseDate":"1965-08-06T12:00:00Z",
              "trackTimeMillis":125667,"artworkUrl100":"https://img.test/100x100bb.jpg"}]}
            """);

        var match = Assert.Single((await services.CreateLookup(http => new ITunesSource(http)).SearchAsync(Yesterday)).Matches);

        Assert.Equal("1965", match[EditableTag.Year]);
        Assert.Equal("The Beatles", match[EditableTag.AlbumArtist]);
        Assert.Equal("https://img.test/1200x1200bb.jpg", match.Covers[0].Full);
        Assert.Equal(Confidence.Strong, match.Confidence);
    }

    [Fact]
    public async Task A_failing_service_does_not_hide_the_others()
    {
        var services = new FakeServices()
            .On("musicbrainz.org", HttpStatusCode.InternalServerError)
            .On("itunes.apple.com", "<html>not json</html>")
            .On("deezer.com/search", DeezerSearch);
        var lookup = services.CreateLookup(http => new MusicBrainzSource(http), http => new DeezerSource(http), http => new ITunesSource(http));

        var result = await lookup.SearchAsync(new TrackQuery("Test Tone", "AC/DC"));

        Assert.Equal("Deezer", Assert.Single(result.Matches).Source);
        Assert.Equal(["MusicBrainz reported an error (500).", "iTunes sent an answer that could not be understood."], result.Problems.Order().Reverse());
    }

    [Fact]
    public async Task A_busy_service_is_asked_again_after_the_time_it_wants()
    {
        var services = new FakeServices { BusyAnswers = 2 }.On("/search", DeezerSearch);

        var result = await services.CreateLookup(http => new DeezerSource(http)).SearchAsync(new TrackQuery("Test Tone", "AC/DC"));

        Assert.Single(result.Matches);
        Assert.Equal(3, services.Requests.Count);
    }

    [Fact]
    public async Task Deezer_errors_are_noticed()
    {
        var services = new FakeServices().On("/search", """{"error":{"type":"Exception","message":"Quota limit exceeded","code":4}}""");

        var result = await services.CreateLookup(http => new DeezerSource(http)).SearchAsync(new TrackQuery("a", "b"));

        Assert.Equal(["Deezer is busy. Try again in a minute."], result.Problems);
    }

    [Fact]
    public async Task Cover_falls_back_to_the_next_place_and_must_be_an_image()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        var services = new FakeServices().On("/page", "<html>").On("/good", png);
        var match = new Match
        {
            Source = "x", Id = "1", Values = new Dictionary<EditableTag, string>(),
            Covers = [new("", "https://a.test/missing"), new("", "https://a.test/page"), new("", "http://a.test/good"), new("", "https://a.test/good")],
        };

        Assert.Equal(png, await services.CreateLookup().DownloadCoverAsync(match, thumbnail: false));
        Assert.Equal(3, services.Requests.Count);
    }

    [Theory]
    [InlineData("Beyoncé", "Beyonce", 1)]
    [InlineData("The Beatles", "beatles", 1)]
    [InlineData("Earth, Wind & Fire", "Earth Wind and Fire", 1)]
    [InlineData("Help! (Deluxe Edition)", "Help!", 1)]
    [InlineData("Yesterday - Remastered 2009", "Yesterday", 1)]
    [InlineData("Umbrella (feat. Jay-Z)", "Umbrella", 1)]
    [InlineData("東京", "東京", 1)]
    [InlineData("!!!", "!!!", 1)]
    [InlineData("Abc", "Xyz", 0)]
    public void Similarity_ignores_what_does_not_matter(string first, string second, double expected) =>
        Assert.Equal(expected, MatchScorer.Similarity(first, second), 2);

    [Theory]
    [InlineData("Yesterday", "The Beatles", "Help!", 125, Confidence.Strong)]
    [InlineData("Yesterday", "The Beatles", "1", 126, Confidence.Possible)]
    [InlineData("Yesterday", "The Beatles", "Helen", 125, Confidence.Possible)]
    [InlineData("Yesterday", "The Beatles", "Help!", 0, Confidence.Possible)]
    [InlineData("Yesterday (Take 1 - Remastered)", "The Beatles", "Help!", 125, Confidence.Weak)]
    [InlineData("Yesterday (Live)", "The Beatles", "Help!", 160, Confidence.Weak)]
    [InlineData("Yesterday", "Boyz II Men", "II", 187, Confidence.Weak)]
    [InlineData("Help!", "The Beatles", "Help!", 125, Confidence.Weak)]
    public void Another_song_or_recording_is_not_a_strong_match(string title, string artist, string album, int seconds, Confidence expected)
    {
        var match = CreateMatch(title, artist, album, seconds);
        Assert.Equal(expected, (match with { Score = MatchScorer.Score(Yesterday, match) }).Confidence);
    }

    [Fact]
    public void Without_an_artist_or_album_there_is_no_strong_match()
    {
        var match = CreateMatch("Yesterday", "The Beatles", "Help!", 125);
        foreach (var query in new[] { Yesterday with { Artist = "" }, Yesterday with { Album = "" } })
        {
            Assert.Equal(Confidence.Possible, (match with { Score = MatchScorer.Score(query, match) }).Confidence);
        }
    }

    [Fact]
    public void The_exact_edition_is_preferred()
    {
        var exact = MatchScorer.Score(Yesterday, CreateMatch("Yesterday", "The Beatles", "Help!", 125));
        var remaster = CreateMatch("Yesterday (Remastered 2009)", "The Beatles", "Help! (Remastered 2009)", 125);
        Assert.InRange(MatchScorer.Score(Yesterday, remaster), 0.9, exact - 0.01);
    }

    [Theory]
    [InlineData("01 - Yesterday.mp3", "Yesterday", "")]
    [InlineData("01 Yesterday.mp3", "Yesterday", "")]
    [InlineData("The Beatles - Yesterday.mp3", "Yesterday", "The Beatles")]
    [InlineData("13. The_Beatles - Help! - Yesterday.mp3", "Yesterday", "The Beatles")]
    [InlineData("99 Luftballons.mp3", "99 Luftballons", "")]
    [InlineData("1979.mp3", "1979", "")]
    public void File_name_is_used_without_tags(string name, string title, string artist)
    {
        var query = TrackQuery.FromFile(new AudioFileSummary { Path = name });
        Assert.Equal((title, artist), (query.Title, query.Artist));
    }

    private static Match CreateMatch(string title, string artist, string album, int seconds) => new()
    {
        Source = "x",
        Id = "1",
        Duration = TimeSpan.FromSeconds(seconds),
        Values = new Dictionary<EditableTag, string>
        {
            [EditableTag.Title] = title, [EditableTag.Artist] = artist, [EditableTag.Album] = album,
        },
    };
}
