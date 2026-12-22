using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using TotalTagger.Lookup;

namespace TotalTagger;

/// <summary>Keeps the user's keys. Only this Windows user on this computer can read the file.</summary>
public sealed class KeyStore(string path)
{
    /// <summary>
    /// The key that identifies this app to AcoustID. It is set when a release is built, and is not a secret of the
    /// user. A key in the settings goes first.
    /// </summary>
    public static string BuiltInAcoustId { get; } = typeof(KeyStore).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(attribute => attribute.Key == "AcoustIdKey")?.Value ?? "";

    /// <summary>Other systems have nothing similar that works everywhere, and an unprotected file is not an option.</summary>
    public static bool CanSave => OperatingSystem.IsWindows();

    public static KeyStore CreateDefault() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TotalTagger", "keys.dat"));

    /// <summary>Returns no keys when there are none, or when another user or computer saved them.</summary>
    public ServiceKeys Load()
    {
        if (!OperatingSystem.IsWindows()) return new ServiceKeys();
        try
        {
            var data = ProtectedData.Unprotect(File.ReadAllBytes(path), optionalEntropy: null, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<ServiceKeys>(data) ?? new ServiceKeys();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        {
            return new ServiceKeys();
        }
    }

    /// <exception cref="IOException">The keys could not be saved.</exception>
    public void Save(ServiceKeys keys)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, ProtectedData.Protect(
                JsonSerializer.SerializeToUtf8Bytes(keys), optionalEntropy: null, DataProtectionScope.CurrentUser));
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or CryptographicException)
        {
            throw new IOException(exception.Message, exception);
        }
    }

    /// <summary>Adds the keys that come with the app.</summary>
    public static ServiceKeys Complete(ServiceKeys keys) => new()
    {
        Discogs = keys.Discogs, LastFm = keys.LastFm, AcoustId = keys.AcoustId.Length > 0 ? keys.AcoustId : BuiltInAcoustId,
    };
}
