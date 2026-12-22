using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using TagDisplay.Core;

namespace TotalTagger.Lookup;

/// <summary>Discogs, which is strong on vinyl and rare releases. It knows releases, not tracks.</summary>
public sealed partial class DiscogsSource(HttpClient http, string token) : ILookupSource, IKeyedService
{
    private const string Address = "https://api.discogs.com";
    private const int ReleasesPerSearch = 3;
    private const double SameTitle = 0.6;

    // 60 requests a minute.
    private readonly ServiceClient _client = new(http, "Discogs", JsonNamingPolicy.SnakeCaseLower, TimeSpan.FromSeconds(1.05))
    {
        Authorization = $"Discogs token={token}",
    };

    public string Name => "Discogs";

    public Task CheckKeyAsync(CancellationToken cancellationToken) =>
        _client.GetAsync<Identity>($"{Address}/oauth/identity", cancellationToken);

    public async Task<IReadOnlyList<Match>> SearchAsync(TrackQuery query, CancellationToken cancellationToken)
    {
        var search = $"track={Uri.EscapeDataString(query.Title)}";
        if (query.Artist.Length > 0) search += $"&artist={Uri.EscapeDataString(query.Artist)}";
        var found = query.Album.Length > 0
            ? await FindAsync($"{search}&release_title={Uri.EscapeDataString(query.Album)}", cancellationToken).ConfigureAwait(false)
            : [];
        if (found.Count == 0) found = await FindAsync(search, cancellationToken).ConfigureAwait(false);

        // Editions of one album differ little, so look at different ones.
        var matches = new List<Match>();
        foreach (var hit in found.DistinctBy(hit => hit.MasterId is > 0 and var master ? master : -hit.Id).Take(ReleasesPerSearch))
        {
            var tracks = CreateMatches(await GetReleaseAsync(hit.Id, cancellationToken).ConfigureAwait(false));
            var best = tracks.MaxBy(track => MatchScorer.Similarity(query.Title, track[EditableTag.Title]));
            if (best is not null && MatchScorer.Similarity(query.Title, best[EditableTag.Title]) >= SameTitle) matches.Add(best);
        }

        return matches;
    }

    public async Task<Match> CompleteAsync(Match match, CancellationToken cancellationToken)
    {
        var release = await GetReleaseAsync(long.Parse(match.Id, CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(false);
        return Complete(match, await GetFirstYearAsync(release, cancellationToken).ConfigureAwait(false));
    }

    public async Task<IReadOnlyList<AlbumHit>> SearchAlbumsAsync(AlbumQuery query, CancellationToken cancellationToken)
    {
        var search = $"release_title={Uri.EscapeDataString(query.Title)}";
        if (query.Artist.Length > 0) search += $"&artist={Uri.EscapeDataString(query.Artist)}";
        var found = await FindAsync(search, cancellationToken).ConfigureAwait(false);
        return
        [
            .. found.Select(hit =>
            {
                // The search only has "Artist - Album".
                var parts = (hit.Title ?? "").Split(" - ", 2);
                return new AlbumHit(
                    hit.Id.ToString(CultureInfo.InvariantCulture), parts[^1].Trim(), parts.Length > 1 ? CleanName(parts[0]) : "", 0);
            }),
        ];
    }

    public async Task<IReadOnlyList<Match>> GetAlbumAsync(string id, CancellationToken cancellationToken)
    {
        var release = await GetReleaseAsync(long.Parse(id, CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(false);
        var year = await GetFirstYearAsync(release, cancellationToken).ConfigureAwait(false);
        return [.. CreateMatches(release).Select(match => Complete(match, year))];
    }

    private static Match Complete(Match match, int? year)
    {
        var values = new TagValues(match.Values);
        values.Set(EditableTag.Year, year);
        return match with { Values = values, IsComplete = true };
    }

    // When the album first came out, not this edition of it.
    private async Task<int?> GetFirstYearAsync(Release release, CancellationToken cancellationToken)
    {
        var year = release.MasterId is > 0 and var master
            ? (await _client.GetAsync<Master>($"{Address}/masters/{master}", cancellationToken).ConfigureAwait(false)).Year
            : release.Year;
        return year is > 0 ? year : null;
    }

    private async Task<IReadOnlyList<Hit>> FindAsync(string search, CancellationToken cancellationToken) =>
        (await _client.GetAsync<Hits>($"{Address}/database/search?type=release&{search}&per_page=25", cancellationToken).ConfigureAwait(false)).Results ?? [];

    private Task<Release> GetReleaseAsync(long id, CancellationToken cancellationToken) =>
        _client.GetAsync<Release>($"{Address}/releases/{id}", cancellationToken);

    private IReadOnlyList<Match> CreateMatches(Release release)
    {
        // Headings are not tracks. Parts of a medley are listed below it.
        var tracks = (release.Tracklist ?? []).Where(track => track.Type is null or "track" or "index").ToList();
        var positions = PositionsOf(tracks);
        var albumArtist = NameOf(release.Artists);
        if (albumArtist == "Various") albumArtist = "Various Artists";
        var image = release.Images?.Find(image => image.Type == "primary") ?? release.Images?.FirstOrDefault();

        return [.. tracks.Select((track, index) =>
        {
            var (disc, number) = positions[index];
            var values = new TagValues();
            values.Set(EditableTag.Title, track.Title);
            values.Set(EditableTag.Artist, track.Artists is { Count: > 0 } artists ? NameOf(artists) : albumArtist);
            values.Set(EditableTag.Album, release.Title);
            values.Set(EditableTag.AlbumArtist, albumArtist);
            values.Set(EditableTag.TrackNumber, number);
            values.Set(EditableTag.TrackTotal, positions.Count(position => position.Disc == disc));
            values.Set(EditableTag.DiscNumber, disc);
            values.Set(EditableTag.DiscTotal, positions.Max(position => position.Disc));
            values.Set(EditableTag.Genre, release.Genres is [var genre, ..] ? genre : null);
            return new Match
            {
                Source = Name,
                Id = release.Id.ToString(CultureInfo.InvariantCulture),
                Values = values,
                Duration = ParseDuration(track.Duration),
                Covers = image is { Uri150: { Length: > 0 } small, Uri: { Length: > 0 } large } ? [new CoverLink(small, large)] : [],
            };
        })];
    }

    // "1-03" and "CD2.4" have a disc. Others, such as "A3" on vinyl, are counted, and their disc is unknown.
    private static List<(int? Disc, int Number)> PositionsOf(List<Track> tracks)
    {
        var parsed = tracks.ConvertAll(track => DiscPosition().Match(track.Position ?? ""));
        return parsed.TrueForAll(position => position.Success)
            ? parsed.ConvertAll(position => ((int?)Parse(position.Groups[1]), Parse(position.Groups[2])))
            : [.. tracks.Select((_, index) => ((int?)null, index + 1))];

        static int Parse(Group group) => int.Parse(group.Value, CultureInfo.InvariantCulture);
    }

    // "3:45" or "1:02:03". Often empty.
    private static TimeSpan ParseDuration(string? text)
    {
        var seconds = 0;
        foreach (var part in (text ?? "").Split(':'))
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number > 999) return TimeSpan.Zero;
            seconds = (seconds * 60) + number;
        }

        return TimeSpan.FromSeconds(seconds);
    }

    private static string NameOf(List<Artist>? artists)
    {
        var text = new System.Text.StringBuilder();
        var separator = "";
        foreach (var artist in artists ?? [])
        {
            text.Append(separator).Append(artist.Anv is { Length: > 0 } nameHere ? nameHere : CleanName(artist.Name ?? ""));
            separator = artist.Join?.Trim() switch
            {
                null or "" => ", ",
                "," => ", ",
                var join => $" {join} ",
            };
        }

        return text.ToString();
    }

    // Artists with the same name are numbered, and ones with a changed name have an asterisk.
    private static string CleanName(string name) => NameSuffix().Replace(name.Trim(), "");

    [GeneratedRegex(@"(\s\(\d+\)|\*)+$")]
    private static partial Regex NameSuffix();

    [GeneratedRegex(@"^(?:CD|Disc)?\s*(\d{1,2})[-.](\d{1,3})$", RegexOptions.IgnoreCase)]
    private static partial Regex DiscPosition();

    private sealed record Identity(long? Id);
    private sealed record Hits(List<Hit>? Results);
    private sealed record Hit(long Id, string? Title, long? MasterId);
    private sealed record Master(int? Year);
    private sealed record Release(
        long Id, string? Title, int? Year, long? MasterId, List<Artist>? Artists, List<Track>? Tracklist, List<Image>? Images, List<string>? Genres);
    private sealed record Artist(string? Name, string? Anv, string? Join);
    private sealed record Track(
        string? Position, [property: System.Text.Json.Serialization.JsonPropertyName("type_")] string? Type,
        string? Title, string? Duration, List<Artist>? Artists);
    private sealed record Image(string? Type, string? Uri, string? Uri150);
}
