using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace MultiTenantApi.Tests;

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

    private async Task<HttpResponseMessage> Send(HttpMethod method, string path, string? tenant, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (tenant is not null)
            request.Headers.TryAddWithoutValidation("X-Tenant-Id", tenant);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        return await _client.SendAsync(request);
    }

    private async Task<Note> Create(string tenant, string title)
    {
        using var response = await Send(HttpMethod.Post, "/api/notes", tenant, new { title, content = "Demo content" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var note = (await response.Content.ReadFromJsonAsync<Note>())!;
        Assert.Equal($"/api/notes/{note.Id}", response.Headers.Location!.OriginalString);
        return note;
    }

    private async Task<List<Note>> List(string tenant)
    {
        using var response = await Send(HttpMethod.Get, "/api/notes", tenant);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<List<Note>>())!;
    }

    [Fact]
    public async Task TenantsHaveIndependentIdentifiersAndLists()
    {
        var a = await Create("acme", "Acme note");
        var b = await Create("globex", "Globex note");
        Assert.Equal(1, a.Id);
        Assert.Equal(1, b.Id);
        Assert.Equal([a], await List("acme"));
        Assert.Equal([b], await List("globex"));
    }

    [Fact]
    public async Task UpdatesAndDeletesAffectOnlyTheCurrentTenant()
    {
        var a = await Create("acme", "Acme note");
        var b = await Create("globex", "Globex note");

        using var update = await Send(HttpMethod.Put, $"/api/notes/{a.Id}", "acme",
            new { title = "Updated", content = "Changed" });
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        Assert.Equal("Updated", (await update.Content.ReadFromJsonAsync<Note>())!.Title);
        Assert.Equal([b], await List("globex"));

        using var delete = await Send(HttpMethod.Delete, $"/api/notes/{a.Id}", "acme");
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Empty(await List("acme"));
        Assert.Equal([b], await List("globex"));
    }

    [Fact]
    public async Task CrossTenantAccessReturnsNotFound()
    {
        await Create("acme", "First");
        var secret = await Create("acme", "Second");

        using var read = await Send(HttpMethod.Get, $"/api/notes/{secret.Id}", "globex");
        using var update = await Send(HttpMethod.Put, $"/api/notes/{secret.Id}", "globex",
            new { title = "Overwrite", content = "Other" });
        using var delete = await Send(HttpMethod.Delete, $"/api/notes/{secret.Id}", "globex");
        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, update.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);

        using var own = await Send(HttpMethod.Get, $"/api/notes/{secret.Id}", "acme");
        Assert.Equal(secret, await own.Content.ReadFromJsonAsync<Note>());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("unknown")]
    [InlineData("acme, globex")]
    public async Task MissingOrUnknownTenantIsRejected(string? tenant)
    {
        using var response = await Send(HttpMethod.Post, "/api/notes", tenant,
            new { title = "Rejected", content = "Demo" });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await List("acme"));
        Assert.Empty(await List("globex"));
    }

    [Fact]
    public async Task MultipleHeaderValuesAreRejected()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/notes");
        request.Headers.TryAddWithoutValidation("X-Tenant-Id", new[] { "acme", "globex" });
        using var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task TenantHeaderIsNormalizedAndReturned()
    {
        using var response = await Send(HttpMethod.Post, "/api/notes", "ACME",
            new { title = "Header wins", content = "Demo", tenantId = "globex" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("acme", response.Headers.GetValues("X-Tenant-Id").Single());
        Assert.Single(await List("acme"));
        Assert.Empty(await List("globex"));

        using var query = await Send(HttpMethod.Get, "/api/notes?tenantId=acme", "globex");
        Assert.Empty((await query.Content.ReadFromJsonAsync<List<Note>>())!);
    }

    [Fact]
    public async Task InvalidNotesAreRejected()
    {
        using var blank = await Send(HttpMethod.Post, "/api/notes", "acme", new { title = " ", content = "Demo" });
        using var missing = await Send(HttpMethod.Post, "/api/notes", "acme", new { title = "Title" });
        Assert.Equal(HttpStatusCode.BadRequest, blank.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Empty(await List("acme"));
    }

    [Fact]
    public async Task HealthEndpointDoesNotRequireATenant()
    {
        using var response = await _client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task ConcurrentRequestsRemainIsolated()
    {
        var tasks = Enumerable.Range(0, 40).Select(i =>
        {
            var tenant = i % 2 == 0 ? "acme" : "globex";
            return Create(tenant, $"{tenant}-{i}");
        });
        await Task.WhenAll(tasks);
        foreach (var tenant in new[] { "acme", "globex" })
        {
            var notes = await List(tenant);
            Assert.Equal(20, notes.Count);
            Assert.All(notes, n => Assert.StartsWith(tenant + "-", n.Title));
            Assert.Equal(Enumerable.Range(1, 20), notes.Select(n => n.Id));
        }
    }

    [Fact]
    public void ScopedServicesFailClosedAndCannotSwitchTenants()
    {
        using var first = _app.Services.CreateScope();
        using var second = _app.Services.CreateScope();
        var repository = first.ServiceProvider.GetRequiredService<NoteRepository>();
        Assert.Throws<InvalidOperationException>(() => repository.List());

        var context = first.ServiceProvider.GetRequiredService<TenantContext>();
        Assert.Same(context, first.ServiceProvider.GetRequiredService<TenantContext>());
        context.Set("acme");
        repository.Create("Scoped", "Demo");
        Assert.Throws<InvalidOperationException>(() => context.Set("globex"));

        var other = second.ServiceProvider.GetRequiredService<TenantContext>();
        Assert.NotSame(context, other);
        other.Set("globex");
        Assert.Empty(second.ServiceProvider.GetRequiredService<NoteRepository>().List());
    }

    [Fact]
    public void RootProviderCannotResolveScopedServices()
    {
        Assert.Throws<InvalidOperationException>(() => _app.Services.GetRequiredService<NoteRepository>());
    }

    [Fact]
    public async Task DeletedIdentifiersAreNotReused()
    {
        var first = await Create("acme", "First");
        using var delete = await Send(HttpMethod.Delete, $"/api/notes/{first.Id}", "acme");
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        var second = await Create("acme", "Second");
        Assert.Equal(2, second.Id);
    }
}
