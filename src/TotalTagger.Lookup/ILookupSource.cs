namespace TotalTagger.Lookup;

/// <summary>A music service. Its methods throw <see cref="LookupException"/> when it cannot answer.</summary>
public interface ILookupSource
{
    string Name { get; }

    /// <summary>Returns matches without a score. When two fit a file equally well, the first is preferred.</summary>
    Task<IReadOnlyList<Match>> SearchAsync(TrackQuery query, CancellationToken cancellationToken);

    /// <summary>Adds what the search did not say, such as the genre.</summary>
    Task<Match> CompleteAsync(Match match, CancellationToken cancellationToken);

    /// <summary>Returns albums with a similar name. When two fit equally well, the first is preferred.</summary>
    Task<IReadOnlyList<AlbumHit>> SearchAlbumsAsync(AlbumQuery query, CancellationToken cancellationToken);

    /// <summary>Returns every track of an album, complete.</summary>
    Task<IReadOnlyList<Match>> GetAlbumAsync(string id, CancellationToken cancellationToken);
}

/// <param name="Artist">Empty when unknown or when the tracks have different artists.</param>
public sealed record AlbumQuery(string Title, string Artist, int FileCount);

public sealed record AlbumHit(string Id, string Title, string Artist, int TrackCount);
