using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TotalTagger.Lookup;

namespace TotalTagger.ViewModels;

/// <summary>Lets the user enter keys, and checks them before they are used.</summary>
public sealed partial class SettingsWindowViewModel : ObservableObject, IDisposable
{
    private readonly ServiceKeys _old;
    private readonly Func<ServiceKeys, TagLookup> _createLookup;
    private readonly Action<ServiceKeys, TagLookup> _apply;
    private readonly CancellationTokenSource _closed = new();

    /// <param name="apply">Saves and uses the keys. Throws <see cref="IOException"/> when they cannot be saved.</param>
    public SettingsWindowViewModel(ServiceKeys keys, Func<ServiceKeys, TagLookup> createLookup, Action<ServiceKeys, TagLookup> apply)
    {
        (_old, _createLookup, _apply) = (keys, createLookup, apply);
        (Discogs, LastFm, AcoustId) = (keys.Discogs, keys.LastFm, keys.AcoustId);
    }

    /// <summary>The keys were saved, so the window can close.</summary>
    public event Action? Saved;

    [ObservableProperty]
    public partial string Discogs { get; set; }

    [ObservableProperty]
    public partial string LastFm { get; set; }

    [ObservableProperty]
    public partial string AcoustId { get; set; }

    [ObservableProperty]
    public partial string Status { get; private set; } = "";

    [ObservableProperty]
    public partial string Problems { get; private set; } = "";

    public string AcoustIdHint => KeyStore.BuiltInAcoustId.Length > 0 ? "Not needed. This version has its own." : "";

    public string Storage => KeyStore.CanSave
        ? "Keys are stored encrypted, so only your Windows account on this computer can read them."
        : "Keys can only be stored safely on Windows. Here they are forgotten when you close the app.";

    [RelayCommand]
    private async Task SaveAsync()
    {
        var keys = new ServiceKeys { Discogs = Discogs.Trim(), LastFm = LastFm.Trim(), AcoustId = AcoustId.Trim() };
        var lookup = _createLookup(keys);
        Problems = "";
        Status = "Checking the keys…";
        try
        {
            var rejected = new List<string>();
            foreach (var service in lookup.KeyedServices.Where(service => IsNew(service.Name, keys)))
            {
                try
                {
                    await service.CheckKeyAsync(_closed.Token);
                }
                catch (LookupException exception) when (exception.IsKeyRejected)
                {
                    rejected.Add($"{service.Name} does not accept this key.");
                }
                catch (LookupException)
                {
                    // Without a connection there is no telling. Looking up tags will say so if it is wrong.
                }
            }

            if (rejected.Count > 0)
            {
                Problems = string.Join('\n', rejected) + "\nNothing was saved.";
                return;
            }

            _apply(keys, lookup);
            Saved?.Invoke();
        }
        catch (OperationCanceledException)
        {
            // The window was closed.
        }
        catch (IOException exception)
        {
            Problems = $"The keys are used now, but could not be saved. {exception.Message}";
        }
        finally
        {
            Status = "";
        }
    }

    // Keys that did not change need no check, nor does the one that comes with the app.
    private bool IsNew(string service, ServiceKeys keys) => service switch
    {
        "Discogs" => keys.Discogs != _old.Discogs,
        "Last.fm" => keys.LastFm != _old.LastFm,
        _ => keys.AcoustId.Length > 0 && keys.AcoustId != _old.AcoustId,
    };

    public void Dispose() => _closed.Cancel();
}
