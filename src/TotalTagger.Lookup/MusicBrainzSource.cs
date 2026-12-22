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

        return
        [
            .. found
                .SelectMany(recording => (recording.Releases ?? []).Select(release => (Recording: recording, Release: release)))
                .OrderByDescending(item => item.Release.Status == "Official")
                .ThenByDescending(item => item.Release.ReleaseGroup is { PrimaryType: "Album", SecondaryTypes: null or [] })
                .ThenBy(item => item.Release.Date is { Length: > 0 } date ? date : "9999", StringComparer.Ordinal)
                .Select(item => CreateMatch(item.Recording, item.Release)),
        ];
    }

    public async Task<Match> CompleteAsync(Match match, CancellationToken cancellationToken)
    {
        var release = await _client.GetAsync<Release>(
            $"{Address}/release/{match.Id}?inc=artist-credits+media+release-groups+genres&fmt=json", cancellationToken).ConfigureAwait(false);

        var values = new TagValues(match.Values);
        values.Set(EditableTag.AlbumArtist, NameOf(release.ArtistCredit));
        values.Set(EditableTag.DiscTotal, release.Media?.Count);

        // When the album first came out, not this edition of it.
        values.SetYear(release.ReleaseGroup?.FirstReleaseDate is { Length: > 0 } first ? first : release.Date);

        // People vote on genres. They do that for the album more often than for one release of it.
        var genre = (release.Genres is { Count: > 0 } own ? own : release.ReleaseGroup?.Genres ?? []).MaxBy(item => item.Count);
        values.Set(EditableTag.Genre, genre?.Name is { } name ? CultureInfo.InvariantCulture.TextInfo.ToTitleCase(name) : null);
        return match with { Values = values };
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

        List<CoverLink> covers = [CoverOf("release", release.Id)];
        if (release.ReleaseGroup is { } group) covers.Add(CoverOf("release-group", group.Id));
        return new Match
        {
            Source = Name,
            Id = release.Id,
            Values = values,
            Duration = TimeSpan.FromMilliseconds(recording.Length ?? 0),
            Covers = covers,
        };
    }

    private static CoverLink CoverOf(string kind, string id) => new(
        $"https://coverartarchive.org/{kind}/{id}/front-250",
        $"https://coverartarchive.org/{kind}/{id}/front-1200");

    private static string Quote(string text) => $"\"{text.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"";

    private static string NameOf(IReadOnlyList<Credit>? credits) =>
        string.Concat((credits ?? []).Select(credit => credit.Name + credit.Joinphrase));

    private sealed record Recordings([property: System.Text.Json.Serialization.JsonPropertyName("recordings")] List<Recording>? Items);
    private sealed record Recording(string? Title, int? Length, List<Credit>? ArtistCredit, List<Release>? Releases, List<string>? Isrcs);
    private sealed record Credit(string? Name, string? Joinphrase);
    private sealed record Release(
        string Id, string? Title, string? Status, string? Date, List<Credit>? ArtistCredit, ReleaseGroup? ReleaseGroup,
        List<Medium>? Media, List<Genre>? Genres);
    private sealed record ReleaseGroup(string Id, string? PrimaryType, string? FirstReleaseDate, List<string>? SecondaryTypes, List<Genre>? Genres);
    private sealed record Medium(int? Position, int? TrackCount, int? TrackOffset);
    private sealed record Genre(string? Name, int Count);
}
