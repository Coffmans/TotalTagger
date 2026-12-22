using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using TagDisplay.Core;

namespace TotalTagger.Lookup;

/// <summary>Recognizes a recording by its sound. AcoustID says which one it is, and MusicBrainz knows its tags.</summary>
public sealed class AudioRecognizer(
    HttpClient http, string key, MusicBrainzSource musicBrainz, Func<string, CancellationToken, Task<AudioPrint>> createPrint) : IKeyedService
{
    private const string Address = "https://api.acoustid.org/v2/lookup";
    private const double LowestCertainty = 0.8;
    private const int LongestSearch = 2;

    // Just too low for a strong match.
    private const double Doubtful = 0.89;

    // Three requests a second.
    private readonly ServiceClient _client =
        new(http, "AcoustID", JsonNamingPolicy.SnakeCaseLower, TimeSpan.FromSeconds(0.35)) { ReadsErrors = true };

    public string Name => "AcoustID";

    // Any ID will do. The key is checked first.
    public Task CheckKeyAsync(CancellationToken cancellationToken) =>
        AskAsync("trackid=9ff43b6a-4f16-427c-93c2-92307ca505e0", cancellationToken);

    /// <summary>Returns matches with a score, best first.</summary>
    /// <exception cref="LookupException">The file could not be read, or a service could not answer.</exception>
    public async Task<IReadOnlyList<Match>> RecognizeAsync(AudioFileSummary file, CancellationToken cancellationToken = default)
    {
        var print = await createPrint(file.Path, cancellationToken).ConfigureAwait(false);
        var answer = await AskAsync(
            $"meta=recordingids&duration={print.Seconds.ToString(CultureInfo.InvariantCulture)}&fingerprint={Uri.EscapeDataString(print.Fingerprint)}",
            cancellationToken).ConfigureAwait(false);

        var recordings = (answer.Results ?? [])
            .Where(result => result.Score >= LowestCertainty)
            .OrderByDescending(result => result.Score)
            .SelectMany(result => result.Recordings ?? [])
            .Select(recording => recording.Id)
            .Distinct().Take(LongestSearch);

        var matches = new List<Match>();
        foreach (var id in recordings)
        {
            var found = await musicBrainz.GetRecordingAsync(id, cancellationToken).ConfigureAwait(false);
            matches.AddRange(found.Select(match => match with { Score = Score(file, match) }));
        }

        return
        [
            .. matches.OrderByDescending(match => Math.Round(match.Score, 2))
                .DistinctBy(match => (match[EditableTag.Title], match[EditableTag.Artist], match[EditableTag.Album])).Take(5),
        ];
    }

    // The sound settles the title and the artist, but not which album it is from.
    private static double Score(AudioFileSummary file, Match match)
    {
        var score = MatchScorer.Score(
            new TrackQuery(match[EditableTag.Title], match[EditableTag.Artist], file.Album.Trim(), file.Duration), match);

        // When the tags say something else, one of the two is wrong.
        var contradicts = Differs(file.Title, match[EditableTag.Title]) || Differs(file.Artist, match[EditableTag.Artist]);
        return contradicts ? Math.Min(score, Doubtful) : score;

        static bool Differs(string old, string found) => old.Trim().Length > 0 && MatchScorer.Similarity(old, found) < 0.6;
    }

    private async Task<Answer> AskAsync(string parameters, CancellationToken cancellationToken)
    {
        var answer = await _client.GetAsync<Answer>(
            $"{Address}?client={Uri.EscapeDataString(key)}&format=json&{parameters}", cancellationToken).ConfigureAwait(false);
        return answer switch
        {
            { Status: "ok" } => answer,
            { Error.Code: 4 } => throw LookupException.KeyRejected(Name),
            { Error.Code: 14 } => throw new LookupException("AcoustID is busy. Try again in a minute."),
            _ => throw new LookupException("AcoustID reported an error."),
        };
    }

    private sealed record Answer(string? Status, Problem? Error, List<Result>? Results);
    private sealed record Problem(int? Code);
    private sealed record Result(double Score, List<Recording>? Recordings);
    private sealed record Recording(string Id);
}

/// <summary>Describes how a recording sounds. The recording cannot be made from it.</summary>
public sealed record AudioPrint(int Seconds, string Fingerprint);

/// <summary>Runs Chromaprint's fpcalc, which listens to the first two minutes.</summary>
public static class Fpcalc
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    /// <summary>Next to the app, as the installer puts it, or wherever the system finds programs.</summary>
    private static string Program
    {
        get
        {
            var bundled = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "fpcalc.exe" : "fpcalc");
            return File.Exists(bundled) ? bundled : "fpcalc";
        }
    }

    public static Task<AudioPrint> CreateAsync(string path, CancellationToken cancellationToken) => CreateAsync(Program, path, cancellationToken);

    public static async Task<AudioPrint> CreateAsync(string program, string path, CancellationToken cancellationToken)
    {
        // A full path, so that a file name cannot be taken for an option.
        var start = new ProcessStartInfo(program, ["-json", Path.GetFullPath(path)])
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
        };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Limit);
        try
        {
            using var process = Process.Start(start)!;
            try
            {
                var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
                var errors = process.StandardError.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                await errors.ConfigureAwait(false);
                using var json = JsonDocument.Parse(await output.ConfigureAwait(false));
                return new AudioPrint(
                    (int)json.RootElement.GetProperty("duration").GetDouble(), json.RootElement.GetProperty("fingerprint").GetString()!);
            }
            catch
            {
                if (!process.HasExited) process.Kill();
                throw;
            }
        }
        catch (Win32Exception exception)
        {
            throw new LookupException("Recognizing a song by its sound needs the program fpcalc, which is missing.", exception);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException
            || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new LookupException("The sound of this file could not be analyzed. It may be too short or damaged.", exception) { IsAboutFile = true };
        }
    }
}
