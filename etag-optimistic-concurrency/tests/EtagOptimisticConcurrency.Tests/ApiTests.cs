using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Xunit;

namespace EtagOptimisticConcurrency.Tests;

public sealed class ApiTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        _app = Api.Build(["--Logging:LogLevel:Default", "None"]);
        _app.Urls.Clear();
        _app.Urls.Add("http://127.0.0.1:0");
        await _app.StartAsync();
        _client = new HttpClient { BaseAddress = new Uri(_app.Urls.First()) };
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    private async Task<(Document Doc, string ETag)> Create()
    {
        var response = await _client.PostAsJsonAsync("/api/documents", new { title = "Plan", content = "Draft" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var doc = (await response.Content.ReadFromJsonAsync<Document>())!;
        Assert.Equal($"/api/documents/{doc.Id}", response.Headers.Location!.OriginalString);
        return (doc, response.Headers.ETag!.ToString());
    }

    private Task<HttpResponseMessage> Send(HttpMethod method, string id, string? header = null,
        string? condition = null, string content = "Changed")
    {
        var request = new HttpRequestMessage(method, $"/api/documents/{id}");
        if (header is not null)
            request.Headers.TryAddWithoutValidation(header, condition);
        if (method == HttpMethod.Put)
            request.Content = JsonContent.Create(new { title = "Plan", content });
        return _client.SendAsync(request);
    }

    [Fact]
    public async Task CreateAndReadReturnVersionedETag()
    {
        var (doc, etag) = await Create();
        Assert.Equal(1, doc.Version);
        Assert.Equal(doc.ETag, etag);
        var read = await Send(HttpMethod.Get, doc.Id);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal(etag, read.Headers.ETag!.ToString());
        Assert.Equal(doc, await read.Content.ReadFromJsonAsync<Document>());
    }

    [Fact]
    public async Task ConditionalGetReturns304UntilDocumentChanges()
    {
        var (doc, etag) = await Create();
        foreach (var condition in new[] { etag, "W/" + etag, "*" })
        {
            var response = await Send(HttpMethod.Get, doc.Id, "If-None-Match", condition);
            Assert.Equal(HttpStatusCode.NotModified, response.StatusCode);
            Assert.Empty(await response.Content.ReadAsByteArrayAsync());
            Assert.Equal(etag, response.Headers.ETag!.ToString());
        }

        var updated = await Send(HttpMethod.Put, doc.Id, "If-Match", etag);
        var changed = await Send(HttpMethod.Get, doc.Id, "If-None-Match", etag);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal(updated.Headers.ETag!.ToString(), changed.Headers.ETag!.ToString());
    }

    [Fact]
    public async Task StaleUpdateCannotOverwriteNewerContent()
    {
        var (doc, original) = await Create();
        var first = await Send(HttpMethod.Put, doc.Id, "If-Match", original, "First editor");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.NotEqual(original, first.Headers.ETag!.ToString());

        var stale = await Send(HttpMethod.Put, doc.Id, "If-Match", original, "Second editor");
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal("application/problem+json", stale.Content.Headers.ContentType!.MediaType);

        var current = (await _client.GetFromJsonAsync<Document>($"/api/documents/{doc.Id}"))!;
        Assert.Equal("First editor", current.Content);
        Assert.Equal(2, current.Version);

        var retry = await Send(HttpMethod.Put, doc.Id, "If-Match", current.ETag, "Merged content");
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(3, (await retry.Content.ReadFromJsonAsync<Document>())!.Version);
    }

    [Theory]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    public async Task WritesRequireIfMatch(string method)
    {
        var (doc, _) = await Create();
        var response = await Send(new HttpMethod(method), doc.Id);
        Assert.Equal((HttpStatusCode)428, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Get, doc.Id)).StatusCode);
    }

    [Fact]
    public async Task WeakETagsCannotAuthorizeWrites()
    {
        var (doc, etag) = await Create();
        var response = await Send(HttpMethod.Put, doc.Id, "If-Match", "W/" + etag);
        Assert.Equal(HttpStatusCode.PreconditionFailed, response.StatusCode);
    }

    [Fact]
    public async Task ETagListsMatchWhenAnyStrongTagMatches()
    {
        var (first, _) = await Create();
        var (second, secondTag) = await Create();
        var list = string.Join(", ", first.ETag, secondTag);
        var read = await Send(HttpMethod.Get, second.Id, "If-None-Match", list);
        Assert.Equal(HttpStatusCode.NotModified, read.StatusCode);
        var write = await Send(HttpMethod.Put, second.Id, "If-Match", list);
        Assert.Equal(HttpStatusCode.OK, write.StatusCode);

        var wrongDocument = await Send(HttpMethod.Put, first.Id, "If-Match", secondTag);
        Assert.Equal(HttpStatusCode.PreconditionFailed, wrongDocument.StatusCode);
    }

    [Theory]
    [InlineData("GET", "not-an-etag")]
    [InlineData("PUT", "not-an-etag")]
    public async Task MalformedHeadersAreRejected(string method, string condition)
    {
        var (doc, _) = await Create();
        var header = method == "GET" ? "If-None-Match" : "If-Match";
        var response = await Send(new HttpMethod(method), doc.Id, header, condition);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task DeleteChecksVersionAndIdentifiersAreNotReused()
    {
        var (doc, original) = await Create();
        var updated = await Send(HttpMethod.Put, doc.Id, "If-Match", "*");
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);

        var stale = await Send(HttpMethod.Delete, doc.Id, "If-Match", original);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        var deleted = await Send(HttpMethod.Delete, doc.Id, "If-Match", updated.Headers.ETag!.ToString());
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(HttpMethod.Get, doc.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed,
            (await Send(HttpMethod.Put, doc.Id, "If-Match", original)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await Send(HttpMethod.Delete, doc.Id, "If-Match", "*")).StatusCode);

        var (next, _) = await Create();
        Assert.NotEqual(doc.Id, next.Id);
    }

    [Fact]
    public async Task InvalidDocumentsDoNotChangeStoredData()
    {
        var bad = await _client.PostAsJsonAsync("/api/documents", new { title = " ", content = "Draft" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var (doc, etag) = await Create();
        var request = new HttpRequestMessage(HttpMethod.Put, $"/api/documents/{doc.Id}")
        {
            Content = JsonContent.Create(new { title = "Valid", content = (string?)null })
        };
        request.Headers.TryAddWithoutValidation("If-Match", etag);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.SendAsync(request)).StatusCode);
        Assert.Equal(doc, await _client.GetFromJsonAsync<Document>($"/api/documents/{doc.Id}"));
    }

    [Fact]
    public async Task ConcurrentUpdatesFromSameVersionHaveOneWinner()
    {
        var (doc, etag) = await Create();
        using var start = new ManualResetEventSlim(false);
        var tasks = Enumerable.Range(0, 8).Select(i => Task.Run(async () =>
        {
            start.Wait();
            return await Send(HttpMethod.Put, doc.Id, "If-Match", etag, $"Editor {i}");
        })).ToArray();
        start.Set();
        var responses = await Task.WhenAll(tasks);

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Equal(7, responses.Count(r => r.StatusCode == HttpStatusCode.PreconditionFailed));
        var current = (await _client.GetFromJsonAsync<Document>($"/api/documents/{doc.Id}"))!;
        Assert.Equal(2, current.Version);
    }
}
