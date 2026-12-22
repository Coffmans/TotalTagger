using System.Globalization;
using System.Text.Json;
using TagDisplay.Core;

namespace TotalTagger.Lookup;

/// <summary>MusicBrainz, with covers from its partner the Cover Art Archive.</summary>
public sealed class MusicBrainzSource(HttpClient http) : ILookupSource
{
    private const string Address = "https://musicbrainz.org/ws/2";
    private const int LengthTolerance = 10_000;

    // MusicBrainz blocks programs that send more than one request a second.
    private readonly ServiceClient _client =
        new(http, "MusicBrainz", JsonNamingPolicy.KebabCaseLower, TimeSpan.FromSeconds(1.1));

    public string Name => "MusicBrainz";

    public async Task<IReadOnlyList<Match>> SearchAsync(TrackQuery query, CancellationToken cancellationToken)
    {
        var search = $"recording:{Quote(query.Title)}";
        if (query.Artist.Length > 0) search += $" AND artist:{Quote(query.Artist)}";

        // A well-known song is on hundreds of releases, many of them bootlegs and compilations, and MusicBrainz
        // returns them in no useful order. So ask for the likely ones first.
        var likely = query.Album.Length > 0
            ? $"{search} AND release:{Quote(query.Album)}"
            : $"{search} AND status:official AND primarytype:album AND NOT secondarytype:compilation AND NOT secondarytype:live";
        if (query.Duration > TimeSpan.Zero)
        {
            var length = (long)query.Duration.TotalMilliseconds;
            likely += $" AND dur:[{Math.Max(0, length - LengthTolerance)} TO {length + LengthTolerance}]";
        }

        var found = await FindAsync(likely, cancellationToken).ConfigureAwait(false);
        if (found.Count == 0) found = await FindAsync(search, cancellationToken).ConfigureAwait(false);

        return CreateMatches(found);
    }

    /// <summary>Returns a recording once for each release it is on, the likeliest first.</summary>
    public async Task<IReadOnlyList<Match>> GetRecordingAsync(string id, CancellationToken cancellationToken) => CreateMatches(
    [
        await _client.GetAsync<Recording>(
            $"{Address}/recording/{Uri.EscapeDataString(id)}?inc=artist-credits+releases+media+release-groups+isrcs&fmt=json", cancellationToken).ConfigureAwait(false),
    ]);

    private IReadOnlyList<Match> CreateMatches(IEnumerable<Recording> recordings) =>
    [
        .. recordings
            .SelectMany(recording => (recording.Releases ?? []).Select(release => (Recording: recording, Release: release)))
            .OrderByDescending(item => item.Release.Status == "Official")
            .ThenByDescending(item => item.Release.ReleaseGroup is { PrimaryType: "Album", SecondaryTypes: null or [] })
            .ThenBy(item => item.Release.Date is { Length: > 0 } date ? date : "9999", StringComparer.Ordinal)
            .Select(item => CreateMatch(item.Recording, item.Release)),
    ];

    public async Task<Match> CompleteAsync(Match match, CancellationToken cancellationToken)
    {
        var release = await _client.GetAsync<Release>(
            $"{Address}/release/{match.Id}?inc=artist-credits+media+release-groups+genres&fmt=json", cancellationToken).ConfigureAwait(false);

        var values = new TagValues(match.Values);
        SetReleaseValues(values, release);
        return match with { Values = values, IsComplete = true };
    }

    public async Task<IReadOnlyList<AlbumHit>> SearchAlbumsAsync(AlbumQuery query, CancellationToken cancellationToken)
    {
        var search = $"release:{Quote(query.Title)}";
        if (query.Artist.Length > 0) search += $" AND artist:{Quote(query.Artist)}";
        var url = $"{Address}/release?query={Uri.EscapeDataString(search)}&limit=100&fmt=json";
        var found = (await _client.GetAsync<Releases>(url, cancellationToken).ConfigureAwait(false)).Items ?? [];
        return
        [
            .. found
                .OrderByDescending(release => release.Status == "Official")
                .ThenBy(release => release.Date is { Length: > 0 } date ? date : "9999", StringComparer.Ordinal)
                .Select(release => new AlbumHit(release.Id, release.Title ?? "", NameOf(release.ArtistCredit), release.TrackCount ?? 0)),
        ];
    }

    public async Task<IReadOnlyList<Match>> GetAlbumAsync(string id, CancellationToken cancellationToken)
    {
        var release = await _client.GetAsync<Release>(
            $"{Address}/release/{id}?inc=recordings+artist-credits+media+release-groups+genres+isrcs&fmt=json", cancellationToken).ConfigureAwait(false);
        return
        [
            .. from medium in release.Media ?? []
               from track in medium.Tracks ?? []
               select CreateMatch(release, medium, track),
        ];
    }

    private Match CreateMatch(Release release, Medium medium, Track track)
    {
        var values = new TagValues();
        values.Set(EditableTag.Title, track.Title);
        values.Set(EditableTag.Artist, NameOf(track.ArtistCredit));
        values.Set(EditableTag.Album, release.Title);
        values.Set(EditableTag.TrackNumber, track.Position);
        values.Set(EditableTag.TrackTotal, medium.TrackCount);
        values.Set(EditableTag.DiscNumber, medium.Position);
        SetReleaseValues(values, release);
        if (track.Recording?.Isrcs is [var isrc]) values.Set(EditableTag.Isrc, isrc);
        return new Match
        {
            Source = Name,
            Id = release.Id,
            Values = values,
            // Vinyl releases often have no lengths of their own.
            Duration = TimeSpan.FromMilliseconds(track.Length ?? track.Recording?.Length ?? 0),
            Covers = CoversOf(release),
            IsComplete = true,
        };
    }

    private static void SetReleaseValues(TagValues values, Release release)
    {
        values.Set(EditableTag.AlbumArtist, NameOf(release.ArtistCredit));
        values.Set(EditableTag.DiscTotal, release.Media?.Count);

        // When the album first came out, not this edition of it.
        values.SetYear(release.ReleaseGroup?.FirstReleaseDate is { Length: > 0 } first ? first : release.Date);

        // People vote on genres. They do that for the album more often than for one release of it.
        var genre = (release.Genres is { Count: > 0 } own ? own : release.ReleaseGroup?.Genres ?? []).MaxBy(item => item.Count);
        values.Set(EditableTag.Genre, genre?.Name is { } name ? CultureInfo.InvariantCulture.TextInfo.ToTitleCase(name) : null);
    }

    private async Task<IReadOnlyList<Recording>> FindAsync(string search, CancellationToken cancellationToken)
    {
        var url = $"{Address}/recording?query={Uri.EscapeDataString(search)}&limit=100&fmt=json";
        return (await _client.GetAsync<Recordings>(url, cancellationToken).ConfigureAwait(false)).Items ?? [];
    }

    private Match CreateMatch(Recording recording, Release release)
    {
        var values = new TagValues();
        values.Set(EditableTag.Title, recording.Title);
        values.Set(EditableTag.Artist, NameOf(recording.ArtistCredit));
        values.Set(EditableTag.Album, release.Title);
        values.Set(EditableTag.AlbumArtist, NameOf(release.ArtistCredit));
        if (release.Media is [var medium, ..])
        {
            // The printed number can be "A3" on vinyl, so count instead.
            values.Set(EditableTag.TrackNumber, medium.TrackOffset + 1);
            values.Set(EditableTag.TrackTotal, medium.TrackCount);
            values.Set(EditableTag.DiscNumber, medium.Position);
        }

        // With several there is no telling which belongs to this release.
        if (recording.Isrcs is [var isrc]) values.Set(EditableTag.Isrc, isrc);

        return new Match
        {
            Source = Name,
            Id = release.Id,
            Values = values,
            Duration = TimeSpan.FromMilliseconds(recording.Length ?? 0),
            Covers = CoversOf(release),
        };
    }

    private static IReadOnlyList<CoverLink> CoversOf(Release release) => release.ReleaseGroup is { } group
        ? [CoverOf("release", release.Id), CoverOf("release-group", group.Id)]
        : [CoverOf("release", release.Id)];

    private static CoverLink CoverOf(string kind, string id) => new(
        $"https://coverartarchive.org/{kind}/{id}/front-250",
        $"https://coverartarchive.org/{kind}/{id}/front-1200");

    private static string Quote(string text) => $"\"{text.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"";

    private static string NameOf(IReadOnlyList<Credit>? credits) =>
        string.Concat((credits ?? []).Select(credit => credit.Name + credit.Joinphrase));

    private sealed record Recordings([property: System.Text.Json.Serialization.JsonPropertyName("recordings")] List<Recording>? Items);
    private sealed record Releases([property: System.Text.Json.Serialization.JsonPropertyName("releases")] List<Release>? Items);
    private sealed record Recording(string? Title, int? Length, List<Credit>? ArtistCredit, List<Release>? Releases, List<string>? Isrcs);
    private sealed record Credit(string? Name, string? Joinphrase);
    private sealed record Release(
        string Id, string? Title, string? Status, string? Date, List<Credit>? ArtistCredit, ReleaseGroup? ReleaseGroup,
        List<Medium>? Media, List<Genre>? Genres, int? TrackCount);
    private sealed record ReleaseGroup(string Id, string? PrimaryType, string? FirstReleaseDate, List<string>? SecondaryTypes, List<Genre>? Genres);
    private sealed record Medium(int? Position, int? TrackCount, int? TrackOffset, List<Track>? Tracks);
    private sealed record Track(int? Position, string? Title, int? Length, List<Credit>? ArtistCredit, Recording? Recording);
    private sealed record Genre(string? Name, int Count);
}
