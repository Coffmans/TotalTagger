using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using TagDisplay.Core;

namespace TotalTagger.Lookup;

/// <summary>The best match for a file, or null when nothing fits.</summary>
public sealed record FileMatch(AudioFileSummary File, Match? Match);

/// <param name="Files">The files of one album, or a single file.</param>
/// <param name="Problems">Why some services did not answer.</param>
public sealed record BatchAnswer(IReadOnlyList<FileMatch> Files, IReadOnlyList<string> Problems);

/// <summary>Looks up many files. Files of the same album are matched together, so they all get the same release.</summary>
/// <remarks>
/// The services are asked one after the other, and only while there is no strong match. That keeps a large batch
/// within what they allow.
/// </remarks>
public sealed partial class BatchLookup(IReadOnlyList<ILookupSource> sources, AudioRecognizer? recognizer = null)
{
    private const int AlbumsPerSource = 2;
    private const int SmallestAlbum = 3;
    private const int FailuresBeforeSkipping = 3;
    private const double LowestAlbumFit = 0.6;

    // Just too low for a strong match.
    private const double Doubtful = 0.89;

    private readonly Dictionary<object, int> _failures = [];

    public async IAsyncEnumerable<BatchAnswer> SearchAsync(
        IEnumerable<AudioFileSummary> files, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var group in files.GroupBy(file => (file.Folder, Album: MatchScorer.Normalize(file.Album))))
        {
            var problems = new List<string>();
            var found = await SearchGroupAsync([.. group], problems, cancellationToken).ConfigureAwait(false);
            yield return new BatchAnswer(found, problems);
        }
    }

    private async Task<IReadOnlyList<FileMatch>> SearchGroupAsync(
        List<AudioFileSummary> files, List<string> problems, CancellationToken cancellationToken)
    {
        var best = files.ConvertAll(file => new FileMatch(file, null));
        if (AlbumQueryFor(files) is { } query)
        {
            foreach (var source in sources)
            {
                var matches = await TryAsync(source, () => MatchAlbumAsync(source, query, files, cancellationToken), problems).ConfigureAwait(false);
                if (matches is not null && Quality(matches) > Quality(best)) best = [.. matches];
                if (best.TrueForAll(IsStrong)) return best;
            }
        }

        // What is not on the album, such as a stray file in its folder.
        for (var i = 0; i < best.Count; i++)
        {
            if (best[i].Match is { Confidence: not Confidence.Weak }) continue;
            var single = await SearchFileAsync(files[i], problems, cancellationToken).ConfigureAwait(false);
            best[i] = new FileMatch(files[i], single);
        }

        return best;
    }

    private async Task<Match?> SearchFileAsync(AudioFileSummary file, List<string> problems, CancellationToken cancellationToken)
    {
        var query = TrackQuery.FromFile(file);
        Match? best = null;
        ILookupSource? bestSource = null;
        foreach (var source in sources)
        {
            var found = await TryAsync(source, () => source.SearchAsync(query, cancellationToken), problems).ConfigureAwait(false);
            foreach (var match in found ?? [])
            {
                var scored = match with { Score = MatchScorer.Score(query, match) };
                if (Math.Round(scored.Score, 2) > Math.Round(best?.Score ?? 0, 2)) (best, bestSource) = (scored, source);
            }

            if (best is { Confidence: Confidence.Strong }) break;
        }

        if (best is null or { Confidence: Confidence.Weak })
        {
            // The last resort, because it has to read the file.
            if (recognizer is null) return null;
            var heard = await TryAsync(recognizer, recognizer.Name, () => recognizer.RecognizeAsync(file, cancellationToken), problems).ConfigureAwait(false);
            if (heard is not [var first, ..]) return null;
            (best, bestSource) = (first, sources.First(source => source.Name == first.Source));
        }

        return best.IsComplete ? best : await TryAsync(bestSource!, () => bestSource!.CompleteAsync(best, cancellationToken), problems).ConfigureAwait(false) ?? best;
    }

    private static async Task<IReadOnlyList<FileMatch>> MatchAlbumAsync(
        ILookupSource source, AlbumQuery query, List<AudioFileSummary> files, CancellationToken cancellationToken)
    {
        var albums = (await source.SearchAlbumsAsync(query, cancellationToken).ConfigureAwait(false))
            .Where(album => Fit(query, album) >= LowestAlbumFit)
            .OrderByDescending(album => Math.Round(Fit(query, album), 2))
            .ThenBy(album => album.TrackCount == files.Count ? 0 : album.TrackCount > files.Count ? 1 : 2)
            .Take(AlbumsPerSource);

        IReadOnlyList<FileMatch> best = files.ConvertAll(file => new FileMatch(file, null));
        foreach (var album in albums)
        {
            var tracks = await source.GetAlbumAsync(album.Id, cancellationToken).ConfigureAwait(false);
            var matches = Assign(files, tracks);
            if (Quality(matches) > Quality(best)) best = matches;
            if (best.All(IsStrong)) break;
        }

        return best;
    }

    /// <summary>Finds the track for each file.</summary>
    internal static IReadOnlyList<FileMatch> Assign(IReadOnlyList<AudioFileSummary> files, IReadOnlyList<Match> tracks)
    {
        var chosen = files.Select(file => Choose(TrackQuery.FromFile(file), tracks)).ToList();

        // Without an album tag, a folder that has exactly the tracks of an album is just as clear.
        var isWholeAlbum = files.Count >= SmallestAlbum && files.Count == tracks.Count
            && chosen.DistinctBy(choice => choice.Track).Count() == tracks.Count;
        if (isWholeAlbum)
        {
            chosen = [.. files.Select(file =>
            {
                var query = TrackQuery.FromFile(file);
                return Choose(query.Album.Length > 0 ? query : query with { Album = tracks[0][EditableTag.Album] }, tracks);
            })];
        }

        // Two files cannot be the same track, so at least one of them is wrong or a duplicate.
        var shared = chosen.CountBy(choice => choice.Track).Where(pair => pair.Value > 1).Select(pair => pair.Key).ToHashSet();
        return [.. files.Zip(chosen, (file, choice) =>
        {
            if (choice.Track < 0) return new FileMatch(file, null);
            var isDoubtful = choice.IsClose || shared.Contains(choice.Track);
            return new FileMatch(file, tracks[choice.Track] with { Score = isDoubtful ? Math.Min(choice.Score, Doubtful) : choice.Score });
        })];
    }

    // IsClose means that another track fits just as well, such as one of two called "Untitled".
    private static (int Track, double Score, bool IsClose) Choose(TrackQuery query, IReadOnlyList<Match> tracks)
    {
        var ranked = tracks.Select((track, index) => (Index: index, Score: MatchScorer.Score(query, track)))
            .OrderByDescending(item => item.Score).Take(2).ToList();
        if (ranked.Count == 0 || ranked[0].Score < 0.7) return (-1, 0, false);
        return (ranked[0].Index, ranked[0].Score, ranked.Count > 1 && ranked[0].Score - ranked[1].Score < 0.01);
    }

    private static AlbumQuery? AlbumQueryFor(List<AudioFileSummary> files)
    {
        var album = files[0].Album.Trim();
        if (album.Length == 0)
        {
            if (files.Count < SmallestAlbum) return null;
            var folder = Path.GetFileName(files[0].Folder).Split(" - ", StringSplitOptions.TrimEntries)[^1];
            album = YearInFolderName().Replace(folder, "").Trim();
        }

        if (album.Length == 0) return null;
        var artists = files.Select(file => TrackQuery.FromFile(file).Artist).DistinctBy(MatchScorer.Normalize).ToList();
        return new AlbumQuery(album, artists.Count == 1 ? artists[0] : "", files.Count);
    }

    private static double Fit(AlbumQuery query, AlbumHit album)
    {
        var title = MatchScorer.Similarity(query.Title, album.Title);
        return query.Artist.Length == 0 ? title : Math.Min(title, Math.Max(
            MatchScorer.Similarity(query.Artist, album.Artist),
            album.Artist.StartsWith("Various", StringComparison.OrdinalIgnoreCase) ? 0.7 : 0));
    }

    // Rounded, so that a tiny difference does not beat the service that comes first.
    private static double Quality(IReadOnlyList<FileMatch> matches) => Math.Round(matches.Average(match => match.Match?.Score ?? 0), 2);

    private static bool IsStrong(FileMatch match) => match.Match is { Confidence: Confidence.Strong };

    // Stops asking a service that keeps failing, because each attempt takes time.
    private Task<T?> TryAsync<T>(ILookupSource source, Func<Task<T>> ask, List<string> problems) where T : class =>
        TryAsync(source, source.Name, ask, problems);

    private async Task<T?> TryAsync<T>(object source, string name, Func<Task<T>> ask, List<string> problems) where T : class
    {
        if (_failures.GetValueOrDefault(source) >= FailuresBeforeSkipping) return null;
        try
        {
            var answer = await ask().ConfigureAwait(false);
            _failures[source] = 0;
            return answer;
        }
        catch (LookupException exception) when (exception.IsAboutFile)
        {
            problems.Add(exception.Message);
            return null;
        }
        catch (LookupException exception)
        {
            var failures = _failures[source] = _failures.GetValueOrDefault(source) + 1;
            problems.Add(failures < FailuresBeforeSkipping ? exception.Message : $"{name} kept failing, so the rest was looked up without it.");
            return null;
        }
    }

    // "1997", "(1997)" or "[1997]" at either end.
    [GeneratedRegex(@"^[(\[]?(19|20)\d\d[)\]]?\s+|\s*[(\[](19|20)\d\d[)\]]$")]
    private static partial Regex YearInFolderName();
}
