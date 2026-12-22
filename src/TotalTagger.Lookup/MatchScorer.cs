using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TagDisplay.Core;

namespace TotalTagger.Lookup;

/// <summary>Says how well a suggested track fits what is known about a file.</summary>
public static partial class MatchScorer
{
    private const double Different = 0.6;

    // Just too low for a strong match, because the album or the length could not be confirmed.
    private const double Unconfirmed = 0.89;

    public static double Score(TrackQuery query, Match match)
    {
        var title = Fit(query.Title, match[EditableTag.Title]);
        var (total, weights) = (title * 0.4, 0.4);
        var limit = title < Different ? 0.5 : 1;

        if (query.Artist.Length > 0)
        {
            var artist = Fit(query.Artist, match[EditableTag.Artist]);
            Add(artist, 0.3);
            if (artist < Different) limit = 0.5;
        }
        else
        {
            // Many songs share a title, so this alone is never a strong match.
            limit = Math.Min(limit, 0.85);
        }

        // The same recording can be on dozens of albums. Without one to compare, the album is a guess.
        var album = Fit(query.Album, match[EditableTag.Album]);
        if (query.Album.Length > 0) Add(album, 0.15);
        if (album < Different) limit = Math.Min(limit, Unconfirmed);

        // Bootlegs in particular have no length.
        if (query.Duration > TimeSpan.Zero && match.Duration == TimeSpan.Zero)
        {
            Add(0.5, 0.15);
            limit = Math.Min(limit, Unconfirmed);
        }
        else if (query.Duration > TimeSpan.Zero)
        {
            // Two seconds is normal between releases. Fifteen means another recording.
            var difference = (query.Duration - match.Duration).Duration().TotalSeconds;
            Add(Math.Clamp((15 - difference) / 13, 0, 1), 0.15);
            if (difference >= 15) limit = Math.Min(limit, 0.85);
        }

        return Math.Min(total / weights, limit);

        void Add(double value, double weight)
        {
            total += value * weight;
            weights += weight;
        }
    }

    // Prefers the exact name to one that differs only in edition or accents.
    private static double Fit(string wanted, string found) =>
        Similarity(wanted, found) - (wanted.Equals(found, StringComparison.OrdinalIgnoreCase) ? 0 : 0.02);

    /// <summary>From 0 (nothing in common) to 1 (the same apart from case, accents, punctuation and edition).</summary>
    public static double Similarity(string first, string second)
    {
        var (a, b) = (Normalize(first), Normalize(second));
        if (a.Length == 0 || b.Length == 0) return 0;
        return 1 - (double)Distance(a, b) / Math.Max(a.Length, b.Length);
    }

    internal static string Normalize(string text)
    {
        var simple = Edition().Replace(text, " ");
        simple = Featuring().Replace(simple, " ").Replace("&", " and ");

        var letters = new StringBuilder();
        foreach (var character in simple.Normalize(NormalizationForm.FormD))
        {
            if (char.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark || character is '\'' or '’') continue;
            letters.Append(char.IsLetterOrDigit(character) ? char.ToLowerInvariant(character) : ' ');
        }

        var words = letters.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length > 1 && words[0] == "the") words = words[1..];

        // Some names are only punctuation, such as "!!!".
        return words.Length > 0 ? string.Join(' ', words) : text.Trim();
    }

    private static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var diagonal = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? diagonal : diagonal + 1;
                diagonal = row[j];
                row[j] = Math.Min(cost, Math.Min(row[j], row[j - 1]) + 1);
            }
        }

        return row[b.Length];
    }

    // "(Remastered 2009)", "[Deluxe Edition]", " - 2011 Remaster" and iTunes' " - Single". Not "(Live)" or "(Take 1 - Remastered)": those are other recordings.
    [GeneratedRegex(@"[(\[](?![^)\]]*\b(live|take|demo|acoustic|remix|instrumental)\b)[^)\]]*\b(remaster(ed)?|deluxe|edition|bonus|explicit|mono|stereo)\b[^)\]]*[)\]]|\s-\s[^-]*\bremaster(ed)?\b[^-]*$|\s-\s(single|ep)$",
        RegexOptions.IgnoreCase)]
    private static partial Regex Edition();

    [GeneratedRegex(@"[(\[](feat|ft|featuring|with)\b[^)\]]*[)\]]|\s(feat\.?|ft\.?|featuring)\s.*$", RegexOptions.IgnoreCase)]
    private static partial Regex Featuring();
}
