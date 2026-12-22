using System.Text.RegularExpressions;
using TagDisplay.Core;

namespace TotalTagger.Lookup;

/// <param name="Files">Best quality first.</param>
/// <param name="IsSameAudio">True when the audio is identical, false when only the title, artist and length match.</param>
public sealed record DuplicateGroup(IReadOnlyList<AudioFileSummary> Files, bool IsSameAudio);

/// <summary>Finds files that are probably the same recording.</summary>
public static partial class DuplicateFinder
{
    private static readonly TimeSpan LengthTolerance = TimeSpan.FromSeconds(3);

    // "Song (1)", "Song - Copy" and "Song - Copy (2)", as browsers and Windows name them.
    [GeneratedRegex(@"( - copy|\(\d{1,2}\))$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CopySuffix();

    /// <param name="files">The files to compare.</param>
    /// <param name="progress">Gets a number from 0 to 1.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    public static async Task<IReadOnlyList<DuplicateGroup>> FindAsync(
        IReadOnlyList<AudioFileSummary> files, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var readable = files.Where(file => file.Error is null).DistinctBy(file => file.Path).ToList();
        var groups = Enumerable.Range(0, readable.Count).ToArray();

        // Reading the audio of every file would take long, and copies always have the same length and format.
        var fingerprints = new string?[readable.Count];
        var candidates = Enumerable.Range(0, readable.Count)
            .GroupBy(i => (readable[i].Duration, readable[i].Format, readable[i].SampleRateHz))
            .Where(group => group.Count() > 1).SelectMany(group => group).ToList();
        var done = 0;
        await Parallel.ForEachAsync(
            candidates, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancellationToken }, (i, _) =>
            {
                fingerprints[i] = AudioFileReader.ReadAudioFingerprint(readable[i].Path);
                progress?.Report((double)Interlocked.Increment(ref done) / candidates.Count);
                return ValueTask.CompletedTask;
            }).ConfigureAwait(false);
        foreach (var same in candidates.Where(i => fingerprints[i] is not null).GroupBy(i => fingerprints[i])) Join([.. same]);

        var named = Enumerable.Range(0, readable.Count)
            .Where(i => readable[i].Title.Length > 0 && readable[i].Artist.Length > 0)
            .GroupBy(i => (MatchScorer.Normalize(readable[i].Title), MatchScorer.Normalize(readable[i].Artist)));
        foreach (var same in named)
        {
            var cluster = new List<int>();
            foreach (var i in same.OrderBy(i => readable[i].Duration))
            {
                if (cluster.Count > 0 && readable[i].Duration - readable[cluster[0]].Duration > LengthTolerance)
                {
                    Join(cluster);
                    cluster.Clear();
                }

                cluster.Add(i);
            }

            Join(cluster);
        }

        return
        [
            .. Enumerable.Range(0, readable.Count).GroupBy(i => groups[i]).Where(group => group.Count() > 1).Select(group => new DuplicateGroup(
                [.. group.Select(i => readable[i])
                    .OrderByDescending(file => file.BitDepth > 0) // Only lossless formats have one.
                    .ThenByDescending(file => file.BitDepth)
                    .ThenByDescending(file => file.BitrateKbps)
                    .ThenByDescending(file => new[] { file.Title, file.Artist, file.Album }.Count(text => text.Length > 0))
                    .ThenBy(file => CopySuffix().IsMatch(Path.GetFileNameWithoutExtension(file.Path)))
                    .ThenBy(file => file.Path.Length)
                    .ThenBy(file => file.Path, StringComparer.Ordinal)],
                group.Select(i => fingerprints[i]).Distinct().Count() == 1 && fingerprints[group.First()] is not null)),
        ];

        // Files can be joined for both reasons, so whole groups become one.
        void Join(List<int> members)
        {
            if (members.Count < 2) return;
            var old = members.Select(i => groups[i]).ToHashSet();
            var target = old.Min();
            for (var i = 0; i < groups.Length; i++)
            {
                if (old.Contains(groups[i])) groups[i] = target;
            }
        }
    }
}
