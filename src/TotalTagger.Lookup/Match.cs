using TagDisplay.Core;

namespace TotalTagger.Lookup;

/// <summary>A small picture to show and a large one to save.</summary>
public sealed record CoverLink(string Thumbnail, string Full);

public enum Confidence
{
    Weak,
    Possible,
    Strong,
}

/// <summary>A track that a service suggests for a file.</summary>
public sealed record Match
{
    public required string Source { get; init; }

    /// <summary>The service's own ID for the track, or for the release it is on.</summary>
    public required string Id { get; init; }

    /// <summary>Only tags that the service knows.</summary>
    public required IReadOnlyDictionary<EditableTag, string> Values { get; init; }

    public TimeSpan Duration { get; init; }

    /// <summary>Places to look for the cover, best first. There may be nothing there.</summary>
    public IReadOnlyList<CoverLink> Covers { get; init; } = [];

    /// <summary>False when the service may know more than its search said.</summary>
    public bool IsComplete { get; init; }

    /// <summary>How well this fits the file, from 0 to 1.</summary>
    public double Score { get; init; }

    public Confidence Confidence => Score switch
    {
        >= 0.9 => Confidence.Strong,
        >= 0.7 => Confidence.Possible,
        _ => Confidence.Weak,
    };

    public string this[EditableTag tag] => Values.GetValueOrDefault(tag, "");
}

/// <summary>Collects tag values, leaving out those that are missing or could not be saved.</summary>
internal sealed class TagValues : Dictionary<EditableTag, string>
{
    public TagValues()
    {
    }

    public TagValues(IReadOnlyDictionary<EditableTag, string> values) : base(values)
    {
    }

    public void Set(EditableTag tag, string? value)
    {
        var text = string.Join(' ', (value ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (text.Length > 0 && TagEdits.Validate(tag, text) is null) this[tag] = text;
    }

    public void Set(EditableTag tag, int? value) => Set(tag, value?.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>Takes the year from a date such as "1965-08-06" or "1965".</summary>
    public void SetYear(string? date) => Set(EditableTag.Year, date is { Length: >= 4 } ? date[..4] : null);
}
