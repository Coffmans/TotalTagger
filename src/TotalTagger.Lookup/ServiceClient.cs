using System.Net;
using System.Text.Json;

namespace TotalTagger.Lookup;

/// <summary>A service could not answer. The message explains why, in words for the user.</summary>
public sealed class LookupException(string message, Exception? innerException = null) : Exception(message, innerException)
{
    /// <summary>The user has to enter another key.</summary>
    public bool IsKeyRejected { get; private init; }

    /// <summary>Only this file is the problem, so others may work.</summary>
    public bool IsAboutFile { get; init; }

    internal static LookupException KeyRejected(string service) =>
        new($"{service} does not accept your key. Check it in Settings.") { IsKeyRejected = true };
}

/// <summary>Fetches JSON from one service.</summary>
internal sealed class ServiceClient(HttpClient http, string service, JsonNamingPolicy naming, TimeSpan minimumInterval = default)
{
    private const int Attempts = 3;
    private static readonly TimeSpan DefaultRetryDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan LongestRetryDelay = TimeSpan.FromSeconds(5);

    private readonly JsonSerializerOptions _json = new() { PropertyNamingPolicy = naming };
    private readonly SemaphoreSlim _gate = new(1);
    private long _lastRequest;

    /// <summary>The header that has the key, for services that want it there.</summary>
    public string? Authorization { get; init; }

    /// <summary>The service explains errors in its answer, so the caller looks at them.</summary>
    public bool ReadsErrors { get; init; }

    public async Task<T> GetAsync<T>(string url, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendAsync(url, cancellationToken).ConfigureAwait(false);

            if (Authorization is not null && response.StatusCode is (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden))
            {
                throw LookupException.KeyRejected(service);
            }

            // Apple answers 403 when it gets too many requests.
            if (IsBusy(response) || (response.StatusCode == HttpStatusCode.Forbidden && !ReadsErrors))
            {
                throw new LookupException($"{service} is busy. Try again in a minute.");
            }

            if (!ReadsErrors || (int)response.StatusCode >= 500) response.EnsureSuccessStatusCode();
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return JsonSerializer.Deserialize<T>(text, _json) ?? throw new JsonException("Empty response");
        }
        catch (JsonException exception)
        {
            throw new LookupException($"{service} sent an answer that could not be understood.", exception);
        }
        catch (HttpRequestException exception)
        {
            throw new LookupException(
                exception.StatusCode is { } status ? $"{service} reported an error ({(int)status})." : $"{service} could not be reached.",
                exception);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new LookupException($"{service} took too long to answer.", exception);
        }
    }

    private async Task<HttpResponseMessage> SendAsync(string url, CancellationToken cancellationToken)
    {
        for (var attempt = 1;; attempt++)
        {
            await WaitForTurnAsync(cancellationToken).ConfigureAwait(false);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (Authorization is not null) request.Headers.TryAddWithoutValidation("Authorization", Authorization);
            var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var delay = response.Headers.RetryAfter?.Delta ?? DefaultRetryDelay;
            if (!IsBusy(response) || attempt == Attempts || delay > LongestRetryDelay) return response;

            response.Dispose();
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }
    }

    private static bool IsBusy(HttpResponseMessage response) =>
        response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable;

    private async Task WaitForTurnAsync(CancellationToken cancellationToken)
    {
        if (minimumInterval == default) return;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var wait = _lastRequest == 0 ? TimeSpan.Zero : minimumInterval - TimeProvider.System.GetElapsedTime(_lastRequest);
            if (wait > TimeSpan.Zero) await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
            _lastRequest = TimeProvider.System.GetTimestamp();
        }
        finally
        {
            _gate.Release();
        }
    }
}
