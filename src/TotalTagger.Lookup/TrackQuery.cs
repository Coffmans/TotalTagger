using System.Text.RegularExpressions;
using TagDisplay.Core;

namespace TotalTagger.Lookup;

/// <summary>What is known about a track. Unknown parts are empty.</summary>
public sealed partial record TrackQuery(string Title, string Artist = "", string Album = "", TimeSpan Duration = default)
{
    /// <summary>Uses the tags, and the file name when there is no title.</summary>
    public static TrackQuery FromFile(AudioFileSummary file)
    {
        var (title, artist) = (file.Title.Trim(), file.Artist.Trim());
        if (title.Length == 0)
        {
            var name = Path.GetFileNameWithoutExtension(file.Path).Replace('_', ' ').Trim();
            var parts = LeadingTrackNumber().Replace(name, "")
                .Split(" - ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            title = parts.Length > 0 ? parts[^1] : name;
            if (artist.Length == 0 && parts.Length > 1) artist = parts[0];
        }

        return new TrackQuery(title, artist, file.Album.Trim(), file.Duration);
    }

    // "01 Song", "1. Song" and "1 - Song", but not "99 Luftballons".
    [GeneratedRegex(@"^(\d{1,3}\s*[-.)]\s*|0\d\s+)(?=\S)")]
    private static partial Regex LeadingTrackNumber();
}
