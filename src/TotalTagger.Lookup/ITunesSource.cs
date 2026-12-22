using System.Globalization;
using System.Text.Json;
using TagDisplay.Core;

namespace TotalTagger.Lookup;

public sealed class ITunesSource(HttpClient http) : ILookupSource
{
    private readonly ServiceClient _client = new(http, "iTunes", JsonNamingPolicy.CamelCase, TimeSpan.FromSeconds(3.1)); // 20 requests a minute.

    public string Name => "iTunes";

    public async Task<IReadOnlyList<Match>> SearchAsync(TrackQuery query, CancellationToken cancellationToken)
    {
        var term = Uri.EscapeDataString($"{query.Artist} {query.Title}".Trim());
        var url = $"https://itunes.apple.com/search?term={term}&media=music&entity=song&limit=50";
        var answer = await _client.GetAsync<Answer>(url, cancellationToken).ConfigureAwait(false);
        return [.. (answer.Results ?? []).Where(song => song.Kind == "song").Select(CreateMatch)];
    }

    // The search already says everything.
    public Task<Match> CompleteAsync(Match match, CancellationToken cancellationToken) => Task.FromResult(match);

    public async Task<IReadOnlyList<AlbumHit>> SearchAlbumsAsync(AlbumQuery query, CancellationToken cancellationToken)
    {
        var term = Uri.EscapeDataString($"{query.Artist} {query.Title}".Trim());
        var url = $"https://itunes.apple.com/search?term={term}&media=music&entity=album&limit=25";
        var answer = await _client.GetAsync<Answer>(url, cancellationToken).ConfigureAwait(false);
        return [.. (answer.Results ?? []).Where(album => album.CollectionId is not null).Select(album => new AlbumHit(
            IdOf(album.CollectionId), album.CollectionName ?? "", album.ArtistName ?? "", album.TrackCount ?? 0))];
    }

    public async Task<IReadOnlyList<Match>> GetAlbumAsync(string id, CancellationToken cancellationToken)
    {
        var answer = await _client.GetAsync<Answer>(
            $"https://itunes.apple.com/lookup?id={id}&entity=song&limit=200", cancellationToken).ConfigureAwait(false);
        return [.. (answer.Results ?? []).Where(song => song.Kind == "song").Select(CreateMatch)];
    }

    private static string IdOf(long? id) => (id ?? 0).ToString(CultureInfo.InvariantCulture);

    private Match CreateMatch(Song song)
    {
        var values = new TagValues();
        values.Set(EditableTag.Title, song.TrackName);
        values.Set(EditableTag.Artist, song.ArtistName);
        values.Set(EditableTag.Album, song.CollectionName);
        values.Set(EditableTag.AlbumArtist, song.CollectionArtistName ?? song.ArtistName);
        values.Set(EditableTag.TrackNumber, song.TrackNumber);
        values.Set(EditableTag.TrackTotal, song.TrackCount);
        values.Set(EditableTag.DiscNumber, song.DiscNumber);
        values.Set(EditableTag.DiscTotal, song.DiscCount);
        values.Set(EditableTag.Genre, song.PrimaryGenreName);
        values.SetYear(song.ReleaseDate);

        // The size is part of the address, and any size can be asked for.
        var artwork = song.ArtworkUrl100 ?? "";
        return new Match
        {
            Source = Name,
            Id = IdOf(song.TrackId),
            Values = values,
            Duration = TimeSpan.FromMilliseconds(song.TrackTimeMillis ?? 0),
            Covers = artwork.Contains("100x100")
                ? [new CoverLink(artwork.Replace("100x100", "300x300"), artwork.Replace("100x100", "1200x1200"))]
                : [],
            IsComplete = true,
        };
    }

    private sealed record Answer(List<Song>? Results);
    private sealed record Song(
        string? Kind, long? TrackId, long? CollectionId, string? TrackName, string? ArtistName, string? CollectionName, string? CollectionArtistName,
        int? TrackNumber, int? TrackCount, int? DiscNumber, int? DiscCount, string? PrimaryGenreName, string? ReleaseDate,
        int? TrackTimeMillis, string? ArtworkUrl100);
}
