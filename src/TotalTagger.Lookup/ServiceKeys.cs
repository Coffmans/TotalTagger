namespace TotalTagger.Lookup;

/// <summary>The user's keys for services that need one. An empty key means that the service is not used.</summary>
/// <remarks>Not a record, because those show their values when they are logged.</remarks>
public sealed class ServiceKeys
{
    public string Discogs { get; init; } = "";
    public string LastFm { get; init; } = "";
    public string AcoustId { get; init; } = "";
}
