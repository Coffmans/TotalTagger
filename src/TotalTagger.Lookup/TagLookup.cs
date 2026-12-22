using TagDisplay.Core;

namespace TotalTagger.Lookup;

/// <param name="Matches">Best first.</param>
/// <param name="Problems">Why some services did not answer.</param>
public sealed record LookupResult(IReadOnlyList<Match> Matches, IReadOnlyList<string> Problems);

/// <summary>Asks every service about a track.</summary>
public sealed class TagLookup(HttpClient http, IReadOnlyList<ILookupSource> sources)
{
    private const int MatchesPerSource = 5;
    private const double LowestScore = 0.4;

    /// <summary>What the services see. MusicBrainz asks for a name that identifies the program.</summary>
    private const string ClientName = "AudioTagLookup/1.0";

    /// <summary>The services that need no account.</summary>
    public static TagLookup CreateDefault()
    {
        var http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(15),
            MaxResponseContentBufferSize = 20 * 1024 * 1024,
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(ClientName);
        return new TagLookup(http, [new MusicBrainzSource(http), new DeezerSource(http), new ITunesSource(http)]);
    }

    public async Task<LookupResult> SearchAsync(TrackQuery query, CancellationToken cancellationToken = default)
    {
        var answers = await Task.WhenAll(sources.Select(source => SearchAsync(source, query, cancellationToken))).ConfigureAwait(false);
        return new LookupResult(
            [.. answers.SelectMany(answer => answer.Matches).OrderByDescending(match => Math.Round(match.Score, 2))],
            [.. answers.Select(answer => answer.Problem).OfType<string>()]);
    }

    public Task<Match> CompleteAsync(Match match, CancellationToken cancellationToken = default) =>
        sources.First(source => source.Name == match.Source).CompleteAsync(match, cancellationToken);

    /// <summary>Returns null when the service has no usable cover.</summary>
    public async Task<byte[]?> DownloadCoverAsync(Match match, bool thumbnail, CancellationToken cancellationToken = default)
    {
        foreach (var link in match.Covers)
        {
            var url = thumbnail ? link.Thumbnail : link.Full;
            if (!url.StartsWith("https://", StringComparison.Ordinal)) continue;
            try
            {
                var image = await http.GetByteArrayAsync(url, cancellationToken).ConfigureAwait(false);
                if (CoverEdit.IsSupportedImage(image)) return image;
            }
            catch (HttpRequestException)
            {
                // Usually because there is no cover here. Try the next place.
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // Too slow.
            }
        }

        return null;
    }

    private static async Task<(IReadOnlyList<Match> Matches, string? Problem)> SearchAsync(
        ILookupSource source, TrackQuery query, CancellationToken cancellationToken)
    {
        try
        {
            var matches = await source.SearchAsync(query, cancellationToken).ConfigureAwait(false);
            return ([.. matches
                .Select(match => match with { Score = MatchScorer.Score(query, match) })
                .Where(match => match.Score >= LowestScore)
                .OrderByDescending(match => Math.Round(match.Score, 2))
                .DistinctBy(match => (match[EditableTag.Title], match[EditableTag.Artist], match[EditableTag.Album], match[EditableTag.Year]))
                .Take(MatchesPerSource)], null);
        }
        catch (LookupException exception)
        {
            return ([], exception.Message);
        }
    }
}
