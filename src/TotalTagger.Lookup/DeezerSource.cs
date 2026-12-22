using System.Text.Json;
using TagDisplay.Core;

namespace TotalTagger.Lookup;

public sealed class DeezerSource(HttpClient http) : ILookupSource
{
    private const string Address = "https://api.deezer.com";

    private readonly ServiceClient _client = new(http, "Deezer", JsonNamingPolicy.SnakeCaseLower, TimeSpan.FromSeconds(0.11)); // 50 requests in 5 seconds.

    public string Name => "Deezer";

    public async Task<IReadOnlyList<Match>> SearchAsync(TrackQuery query, CancellationToken cancellationToken)
    {
        var found = query.Artist.Length > 0
            ? await FindAsync($"artist:{Quote(query.Artist)} track:{Quote(query.Title)}", cancellationToken).ConfigureAwait(false)
            : [];

        // The exact search misses small differences in spelling.
        if (found.Count == 0) found = await FindAsync($"{query.Artist} {query.Title}".Trim(), cancellationToken).ConfigureAwait(false);
        return [.. found.Select(CreateMatch)];
    }

    // Deezer has dates, but for older music they are when it was added to Deezer, so there is no year here.
    // Deezer counts the tracks of all discs together, so it cannot say how many are on this one.
    public async Task<Match> CompleteAsync(Match match, CancellationToken cancellationToken)
    {
        var track = Check(await _client.GetAsync<Track>($"{Address}/track/{match.Id}", cancellationToken).ConfigureAwait(false));
        var values = new TagValues(match.Values);
        SetTrackValues(values, track);

        if (track.Album is { } link)
        {
            var album = Check(await _client.GetAsync<Album>($"{Address}/album/{link.Id}", cancellationToken).ConfigureAwait(false));
            SetAlbumValues(values, album);
        }

        return match with { Values = values, IsComplete = true };
    }

    // The exact search that works for tracks finds no albums.
    public async Task<IReadOnlyList<AlbumHit>> SearchAlbumsAsync(AlbumQuery query, CancellationToken cancellationToken)
    {
        var url = $"{Address}/search/album?q={Uri.EscapeDataString($"{query.Artist} {query.Title}".Trim())}&limit=25";
        var found = Check(await _client.GetAsync<Albums>(url, cancellationToken).ConfigureAwait(false)).Data ?? [];
        return [.. found.Select(album => new AlbumHit(IdOf(album.Id), album.Title ?? "", album.Artist?.Name ?? "", album.NbTracks ?? 0))];
    }

    public async Task<IReadOnlyList<Match>> GetAlbumAsync(string id, CancellationToken cancellationToken)
    {
        var album = Check(await _client.GetAsync<Album>($"{Address}/album/{id}", cancellationToken).ConfigureAwait(false));
        var tracks = Check(await _client.GetAsync<Results>($"{Address}/album/{id}/tracks?limit=500", cancellationToken).ConfigureAwait(false)).Data ?? [];
        return [.. tracks.Select(track =>
        {
            var match = CreateMatch(track with { Album = album });
            var values = new TagValues(match.Values);
            SetTrackValues(values, track);
            SetAlbumValues(values, album);
            values.Set(EditableTag.TrackTotal, tracks.Count(other => other.DiskNumber == track.DiskNumber));
            values.Set(EditableTag.DiscTotal, tracks.Max(other => other.DiskNumber));
            return match with { Values = values, IsComplete = true };
        })];
    }

    private static void SetTrackValues(TagValues values, Track track)
    {
        values.Set(EditableTag.TrackNumber, track.TrackPosition);
        values.Set(EditableTag.DiscNumber, track.DiskNumber);
        values.Set(EditableTag.Isrc, track.Isrc);
    }

    private static void SetAlbumValues(TagValues values, Album album)
    {
        values.Set(EditableTag.AlbumArtist, album.Artist?.Name);
        values.Set(EditableTag.Genre, album.Genres?.Data is [var genre, ..] ? genre.Name : null);
    }

    private static string IdOf(long id) => id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private async Task<IReadOnlyList<Track>> FindAsync(string search, CancellationToken cancellationToken)
    {
        var url = $"{Address}/search?q={Uri.EscapeDataString(search)}&limit=25";
        return Check(await _client.GetAsync<Results>(url, cancellationToken).ConfigureAwait(false)).Data ?? [];
    }

    private Match CreateMatch(Track track)
    {
        var values = new TagValues();
        values.Set(EditableTag.Title, track.Title);
        values.Set(EditableTag.Artist, track.Artist?.Name);
        values.Set(EditableTag.Album, track.Album?.Title);
        return new Match
        {
            Source = Name,
            Id = IdOf(track.Id),
            Values = values,
            Duration = TimeSpan.FromSeconds(track.Duration ?? 0),
            Covers = track.Album is { CoverMedium: { Length: > 0 } small, CoverXl: { Length: > 0 } large } ? [new CoverLink(small, large)] : [],
        };
    }

    // Deezer reports errors, including too many requests, in an answer that otherwise looks successful.
    private static T Check<T>(T answer) where T : Answer => answer.Error switch
    {
        null => answer,
        { Code: 4 } => throw new LookupException("Deezer is busy. Try again in a minute."),
        _ => throw new LookupException("Deezer reported an error."),
    };

    private static string Quote(string text) => $"\"{text.Replace('"', ' ')}\"";

    private record Answer
    {
        public Problem? Error { get; init; }
    }

    private sealed record Problem(int? Code);
    private sealed record Results(List<Track>? Data) : Answer;
    private sealed record Track(
        long Id, string? Title, int? Duration, Artist? Artist, Album? Album, int? TrackPosition, int? DiskNumber,
        string? Isrc) : Answer;
    private sealed record Artist(string? Name);
    private sealed record Album(
        long Id, string? Title, string? CoverMedium, string? CoverXl, Artist? Artist, Genres? Genres, int? NbTracks) : Answer;
    private sealed record Albums(List<Album>? Data) : Answer;
    private sealed record Genres(List<Genre>? Data);
    private sealed record Genre(string? Name);
}
