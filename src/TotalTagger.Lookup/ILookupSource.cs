namespace TotalTagger.Lookup;

/// <summary>A music service. Its methods throw <see cref="LookupException"/> when it cannot answer.</summary>
public interface ILookupSource
{
    string Name { get; }

    /// <summary>Returns matches without a score. When two fit a file equally well, the first is preferred.</summary>
    Task<IReadOnlyList<Match>> SearchAsync(TrackQuery query, CancellationToken cancellationToken);

    /// <summary>Adds what the search did not say, such as the genre.</summary>
    Task<Match> CompleteAsync(Match match, CancellationToken cancellationToken);
}
