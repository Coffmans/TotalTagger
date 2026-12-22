using System.Runtime.CompilerServices;
using TagDisplay.Core;

namespace TotalTagger.Lookup;

/// <param name="Matches">Best first.</param>
/// <param name="Problems">Why some services did not answer.</param>
public sealed record LookupResult(IReadOnlyList<Match> Matches, IReadOnlyList<string> Problems);

/// <summary>Asks every service about a track.</summary>
/// <param name="recognizer">Null when there is no key for it.</param>
public sealed class TagLookup(HttpClient http, IReadOnlyList<ILookupSource> sources, AudioRecognizer? recognizer = null)
{
    private const int MatchesPerSource = 5;
    private const double LowestScore = 0.4;

    /// <summary>What the services see. MusicBrainz asks for a name that identifies the program.</summary>
    private const string ClientName = "AudioTagLookup/1.0";

    /// <summary>The services that need no key, and those the user has a key for.</summary>
    public static TagLookup Create(ServiceKeys keys)
    {
        var http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(15),
            MaxResponseContentBufferSize = 20 * 1024 * 1024,
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(ClientName);
        var musicBrainz = new MusicBrainzSource(http);
        List<ILookupSource> sources = [musicBrainz, new DeezerSource(http), new ITunesSource(http)];
        if (keys.Discogs.Length > 0) sources.Add(new DiscogsSource(http, keys.Discogs));
        if (keys.LastFm.Length > 0) sources.Add(new LastFmSource(http, keys.LastFm));
        return new TagLookup(http, sources,
            keys.AcoustId.Length > 0 ? new AudioRecognizer(http, keys.AcoustId, musicBrainz, Fpcalc.CreateAsync) : null);
    }

    public bool CanRecognize => recognizer is not null;

    /// <summary>The services that have a key, to check it.</summary>
    public IEnumerable<IKeyedService> KeyedServices =>
        [.. sources.OfType<IKeyedService>(), .. recognizer is null ? Array.Empty<IKeyedService>() : [recognizer]];

    /// <summary>Finds out by its sound which recording a file has.</summary>
    /// <exception cref="LookupException">That was not possible.</exception>
    public Task<IReadOnlyList<Match>> RecognizeAsync(AudioFileSummary file, CancellationToken cancellationToken = default) =>
        recognizer?.RecognizeAsync(file, cancellationToken)
        ?? throw new LookupException("To recognize songs by their sound, add an AcoustID key in Settings.");

    public async Task<LookupResult> SearchAsync(TrackQuery query, CancellationToken cancellationToken = default)
    {
        var matches = new List<Match>();
        var problems = new List<string>();
        await foreach (var answer in SearchEachAsync(query, cancellationToken).ConfigureAwait(false))
        {
            matches.AddRange(answer.Matches);
            problems.AddRange(answer.Problems);
        }

        return new LookupResult([.. matches.Order(Comparer<Match>.Create(Compare))], problems);
    }

    /// <summary>Returns the answer of each service as soon as it is there, because some can be slow.</summary>
    public async IAsyncEnumerable<LookupResult> SearchEachAsync(
        TrackQuery query, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var searches = sources.Select(source => SearchAsync(source, query, cancellationToken)).ToList();
        await foreach (var search in Task.WhenEach(searches).ConfigureAwait(false))
        {
            yield return await search.ConfigureAwait(false);
        }
    }

    /// <summary>Puts the best match first. Between equals, the services keep their own order.</summary>
    public int Compare(Match first, Match second)
    {
        var byScore = Math.Round(second.Score, 2).CompareTo(Math.Round(first.Score, 2));
        return byScore != 0 ? byScore : IndexOf(first).CompareTo(IndexOf(second));

        int IndexOf(Match match) => sources.TakeWhile(source => source.Name != match.Source).Count();
    }

    public BatchLookup CreateBatch() => new(sources, recognizer);

    public Task<Match> CompleteAsync(Match match, CancellationToken cancellationToken = default) => match.IsComplete
        ? Task.FromResult(match)
        : sources.First(source => source.Name == match.Source).CompleteAsync(match, cancellationToken);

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

    private static async Task<LookupResult> SearchAsync(
        ILookupSource source, TrackQuery query, CancellationToken cancellationToken)
    {
        try
        {
            var matches = await source.SearchAsync(query, cancellationToken).ConfigureAwait(false);
            return new LookupResult([.. matches
                .Select(match => match with { Score = MatchScorer.Score(query, match) })
                .Where(match => match.Score >= LowestScore)
                .OrderByDescending(match => Math.Round(match.Score, 2))
                .DistinctBy(match => (match[EditableTag.Title], match[EditableTag.Artist], match[EditableTag.Album]))
                .Take(MatchesPerSource)], []);
        }
        catch (LookupException exception)
        {
            return new LookupResult([], [exception.Message]);
        }
    }
}
