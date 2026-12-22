using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using TagDisplay.Core;

namespace TotalTagger.Lookup;

public sealed class LastFmSource(HttpClient http, string key) : ILookupSource, IKeyedService
{
    private const string Address = "https://ws.audioscrobbler.com/2.0/";
    private const int TracksPerSearch = 3;

    // What Last.fm sends when it has no cover: a grey star.
    private const string NoCover = "2a96cbd8b46e442fc41c2b86b821562f";

    private readonly ServiceClient _client = new(http, "Last.fm", JsonNamingPolicy.CamelCase, TimeSpan.FromSeconds(0.25)) { ReadsErrors = true };

    public string Name => "Last.fm";

    public Task CheckKeyAsync(CancellationToken cancellationToken) =>
        AskAsync("artist.getinfo", cancellationToken, ("artist", "Cher"));

    public async Task<IReadOnlyList<Match>> SearchAsync(TrackQuery query, CancellationToken cancellationToken)
    {
        if (query.Artist.Length > 0) return await FindAsync(query.Artist, query.Title).ConfigureAwait(false);

        var matches = new List<Match>();
        var found = await AskAsync("track.search", cancellationToken, ("track", query.Title), ("limit", "10")).ConfigureAwait(false);
        foreach (var hit in (found?.Results?.Trackmatches?.Track ?? []).Take(TracksPerSearch))
        {
            if (hit is { Name: { } name, Artist: { } artist }) matches.AddRange(await FindAsync(artist, name).ConfigureAwait(false));
        }

        return matches;

        async Task<IReadOnlyList<Match>> FindAsync(string artist, string title)
        {
            var answer = await AskAsync("track.getinfo", cancellationToken, ("artist", artist), ("track", title), ("autocorrect", "1")).ConfigureAwait(false);
            return answer?.Track is { } track ? [CreateMatch(track)] : [];
        }
    }

    // The search already asked for everything.
    public Task<Match> CompleteAsync(Match match, CancellationToken cancellationToken) => Task.FromResult(match);

    public async Task<IReadOnlyList<AlbumHit>> SearchAlbumsAsync(AlbumQuery query, CancellationToken cancellationToken)
    {
        var found = await AskAsync("album.search", cancellationToken, ("album", query.Title), ("limit", "30")).ConfigureAwait(false);
        return
        [
            .. (found?.Results?.Albummatches?.Album ?? [])
                .Where(album => album is { Name.Length: > 0, Artist.Length: > 0 })
                .Select(album => new AlbumHit($"{album.Artist}\n{album.Name}", album.Name!, album.Artist!, 0)),
        ];
    }

    public async Task<IReadOnlyList<Match>> GetAlbumAsync(string id, CancellationToken cancellationToken)
    {
        var parts = id.Split('\n');
        var answer = await AskAsync("album.getinfo", cancellationToken, ("artist", parts[0]), ("album", parts[1])).ConfigureAwait(false);
        if (answer?.Album is not { Tracks.Track: { Count: > 0 } tracks } album) return [];
        return [.. tracks.Select((track, index) =>
        {
            var values = new TagValues();
            values.Set(EditableTag.Title, track.Name);
            values.Set(EditableTag.Artist, track.Artist?.Name);
            values.Set(EditableTag.Album, album.Name);
            values.Set(EditableTag.AlbumArtist, album.Artist);
            values.Set(EditableTag.TrackNumber, track.Attributes?.Rank ?? index + 1);
            values.Set(EditableTag.Genre, GenreOf(album.Tags));
            return CreateMatch(values, TimeSpan.FromSeconds(track.Duration ?? 0), album.Image);
        })];
    }

    private Match CreateMatch(TrackInfo track)
    {
        var values = new TagValues();
        values.Set(EditableTag.Title, track.Name);
        values.Set(EditableTag.Artist, track.Artist?.Name);
        values.Set(EditableTag.Album, track.Album?.Title);
        values.Set(EditableTag.AlbumArtist, track.Album?.Artist);
        values.Set(EditableTag.TrackNumber, track.Album?.Attributes?.Position);
        values.Set(EditableTag.Genre, GenreOf(track.Toptags));
        return CreateMatch(values, TimeSpan.FromMilliseconds(track.Duration ?? 0), track.Album?.Image);
    }

    private Match CreateMatch(TagValues values, TimeSpan duration, List<Image>? images) => new()
    {
        Source = Name,
        Id = $"{values.GetValueOrDefault(EditableTag.Artist)}\n{values.GetValueOrDefault(EditableTag.Title)}",
        Values = values,
        Duration = duration,
        Covers = CoversOf(images),
        IsComplete = true,
    };

    private static IReadOnlyList<CoverLink> CoversOf(List<Image>? images)
    {
        var small = (images?.Find(image => image.Size == "large") ?? images?.LastOrDefault())?.Address;
        if (small is not { Length: > 0 } || small.Contains(NoCover, StringComparison.Ordinal)) return [];

        // Addresses are like ".../i/u/174s/abc.png". Without the size it is the picture as it was uploaded.
        var parts = small.Split("/i/u/");
        var full = parts.Length == 2 && parts[1].Split('/') is [_, var file] ? $"{parts[0]}/i/u/{file}" : small;
        return full == small ? [new CoverLink(small, small)] : [new CoverLink(small, full), new CoverLink(small, small)];
    }

    // People tag music with anything, such as "seen live" or a year, so only take what is surely a genre.
    private static string? GenreOf(Tags? tags) => tags?.Tag?
        .Select(tag => tag.Name ?? "")
        .Where(Genres.Contains)
        .Select(CultureInfo.InvariantCulture.TextInfo.ToTitleCase)
        .FirstOrDefault();

    private static readonly HashSet<string> Genres = new(
    [
        "acoustic", "alternative", "alternative rock", "ambient", "bluegrass", "blues", "blues rock", "bossa nova", "britpop",
        "celtic", "chillout", "classic rock", "classical", "country", "dance", "death metal", "disco", "downtempo",
        "drum and bass", "dub", "dubstep", "electronic", "electronica", "emo", "experimental", "folk", "folk rock", "funk", "garage rock",
        "gospel", "gothic", "grunge", "hard rock", "hardcore", "heavy metal", "hip hop", "hip-hop", "house", "idm", "indie", "indie pop",
        "indie rock", "industrial", "instrumental", "jazz", "k-pop", "latin", "lounge", "metal", "new age", "new wave", "opera", "pop",
        "pop rock", "post-punk", "post-rock", "power metal", "progressive metal", "progressive rock", "psychedelic", "psychedelic rock",
        "punk", "punk rock", "rap", "reggae", "rhythm and blues", "rnb", "rock", "rockabilly", "shoegaze", "singer-songwriter", "ska",
        "soft rock", "soul", "soundtrack", "swing", "synthpop", "techno", "thrash metal", "trance", "trip-hop", "world",
    ], StringComparer.OrdinalIgnoreCase);

    /// <summary>Returns null when Last.fm has nothing with this name.</summary>
    private async Task<Answer?> AskAsync(string method, CancellationToken cancellationToken, params (string Name, string Value)[] parameters)
    {
        var url = $"{Address}?method={method}&format=json&api_key={Uri.EscapeDataString(key)}"
            + string.Concat(parameters.Select(parameter => $"&{parameter.Name}={Uri.EscapeDataString(parameter.Value)}"));
        var answer = await _client.GetAsync<Answer>(url, cancellationToken).ConfigureAwait(false);
        return answer.Error switch
        {
            null => answer,
            6 => null,
            4 or 10 or 26 => throw LookupException.KeyRejected(Name),
            11 or 16 or 29 => throw new LookupException("Last.fm is busy. Try again in a minute."),
            _ => throw new LookupException("Last.fm reported an error."),
        };
    }

    private sealed record Answer(int? Error, Results? Results, TrackInfo? Track, AlbumInfo? Album);
    private sealed record Results(TrackMatches? Trackmatches, AlbumMatches? Albummatches);
    private sealed record TrackMatches(List<Hit>? Track);
    private sealed record AlbumMatches(List<Hit>? Album);
    private sealed record Hit(string? Name, string? Artist);
    private sealed record TrackInfo(
        string? Name, [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] int? Duration,
        Artist? Artist, TrackAlbum? Album, [property: JsonConverter(typeof(LenientConverter<Tags>))] Tags? Toptags);
    private sealed record TrackAlbum(
        string? Artist, string? Title, List<Image>? Image, [property: JsonPropertyName("@attr")] Attributes? Attributes);
    private sealed record AlbumInfo(
        string? Name, string? Artist, List<Image>? Image, Tracks? Tracks, [property: JsonConverter(typeof(LenientConverter<Tags>))] Tags? Tags);
    private sealed record Tracks([property: JsonConverter(typeof(OneOrManyConverter<AlbumTrack>))] List<AlbumTrack>? Track);
    private sealed record AlbumTrack(
        string? Name, [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] int? Duration, Artist? Artist,
        [property: JsonPropertyName("@attr")] Attributes? Attributes);
    private sealed record Attributes(
        [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] int? Rank,
        [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] int? Position);
    private sealed record Artist(string? Name);
    private sealed record Image([property: JsonPropertyName("#text")] string? Address, string? Size);
    private sealed record Tags([property: JsonConverter(typeof(OneOrManyConverter<Tag>))] List<Tag>? Tag);
    private sealed record Tag(string? Name);

    /// <summary>Last.fm leaves out the list when there is only one item.</summary>
    private sealed class OneOrManyConverter<T> : JsonConverter<List<T>>
    {
        public override List<T>? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.StartArray) return JsonSerializer.Deserialize<List<T>>(ref reader, options);
            return JsonSerializer.Deserialize<T>(ref reader, options) is { } item ? [item] : null;
        }

        public override void Write(Utf8JsonWriter writer, List<T> value, JsonSerializerOptions options) => throw new NotSupportedException();
    }

    /// <summary>Last.fm sends an empty text instead of an object without content.</summary>
    private sealed class LenientConverter<T> : JsonConverter<T> where T : class
    {
        public override T? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.StartObject) return JsonSerializer.Deserialize<T>(ref reader, options);
            reader.Skip();
            return null;
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => throw new NotSupportedException();
    }
}
