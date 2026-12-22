using System.Net;
using TotalTagger.Lookup;

namespace TotalTagger.Tests;

/// <summary>Answers requests from a list of address parts. Anything else is not found.</summary>
internal sealed class FakeServices : HttpMessageHandler
{
    private readonly List<(string Part, Func<HttpResponseMessage> Answer)> _answers = [];

    public List<string> Requests { get; } = [];

    public FakeServices On(string part, string json) => On(part, () => new HttpResponseMessage { Content = new StringContent(json) });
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
        lock (Requests) Requests.Add(url);
        return _answers.Find(answer => url.Contains(answer.Part)).Answer?.Invoke() ?? new HttpResponseMessage(HttpStatusCode.NotFound);
    }
}
