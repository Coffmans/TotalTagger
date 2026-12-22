using System.Net;
using TotalTagger.Lookup;

namespace TotalTagger.Tests;

/// <summary>Answers requests from a list of address parts. Anything else is not found.</summary>
internal sealed class FakeServices : HttpMessageHandler
{
    private readonly List<(string Part, Func<HttpResponseMessage> Answer)> _answers = [];

    public List<string> Requests { get; } = [];

    public List<string> Authorizations { get; } = [];

    /// <summary>How many requests to turn away at first.</summary>
    public int BusyAnswers { get; init; }

    public FakeServices On(string part, string json) => On(part, () => new HttpResponseMessage { Content = new StringContent(json) });
    public FakeServices On(string part, string json, HttpStatusCode status) => On(part, () => new HttpResponseMessage(status) { Content = new StringContent(json) });
    public FakeServices On(string part, byte[] data) => On(part, () => new HttpResponseMessage { Content = new ByteArrayContent(data) });
    public FakeServices On(string part, HttpStatusCode status) => On(part, () => new HttpResponseMessage(status));

    private FakeServices On(string part, Func<HttpResponseMessage> answer)
    {
        _answers.Add((part, answer));
        return this;
    }

    public TagLookup CreateLookup(params Func<HttpClient, ILookupSource>[] sources)
    {
        var http = new HttpClient(this);
        return new TagLookup(http, [.. sources.Select(create => create(http))]);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        await Task.Yield();
        var url = Uri.UnescapeDataString(request.RequestUri!.ToString());
        lock (Requests)
        {
            Requests.Add(url);
            if (request.Headers.TryGetValues("Authorization", out var values)) Authorizations.AddRange(values);
            if (Requests.Count <= BusyAnswers)
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Headers = { RetryAfter = new(TimeSpan.Zero) } };
            }
        }

        return _answers.Find(answer => url.Contains(answer.Part)).Answer?.Invoke() ?? new HttpResponseMessage(HttpStatusCode.NotFound);
    }
}
