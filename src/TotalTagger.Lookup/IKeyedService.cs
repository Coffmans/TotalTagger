namespace TotalTagger.Lookup;

/// <summary>A service that needs a key.</summary>
public interface IKeyedService
{
    string Name { get; }

    /// <summary>Asks the service whether it accepts the key.</summary>
    /// <exception cref="LookupException">It does not, or it could not be asked.</exception>
    Task CheckKeyAsync(CancellationToken cancellationToken);
}
