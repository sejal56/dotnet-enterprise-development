using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace CqrsMediatorApi.Tests;

public sealed class ApiTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        _app = Api.Build(["--urls", "http://127.0.0.1:0", "--Logging:LogLevel:Default", "None"]);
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

    private async Task<Product> Create(string name = "Keyboard", int stock = 5)
    {
        var response = await _client.PostAsJsonAsync("/api/products", new { name, price = 49.5m, stock });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<Product>())!;
    }

    [Fact]
    public async Task CreateCommandAndGetQueryReturnSameProduct()
    {
        var response = await _client.PostAsJsonAsync("/api/products", new { name = "  Keyboard ", price = 49.5m, stock = 5 });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var product = (await response.Content.ReadFromJsonAsync<Product>())!;
        Assert.Equal("Keyboard", product.Name);
        var fetched = await _client.GetFromJsonAsync<Product>(response.Headers.Location);
        Assert.Equal(product, fetched);
    }

    [Theory]
    [InlineData("", 10, 1)]
    [InlineData("Mouse", 0, 1)]
    [InlineData("Mouse", 10, -1)]
    public async Task ValidationPipelineRejectsInvalidCommands(string name, int price, int stock)
    {
        var response = await _client.PostAsJsonAsync("/api/products", new { name, price, stock });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty((await _client.GetFromJsonAsync<List<Product>>("/api/products"))!);
        var audit = await _client.GetFromJsonAsync<Dictionary<string, int>>("/api/audit");
        Assert.Equal(1, audit!["CreateProduct"]);
    }

    [Fact]
    public async Task DuplicateProductNameIsConflict()
    {
        await Create("Keyboard");
        var response = await _client.PostAsJsonAsync("/api/products", new { name = "keyboard", price = 10, stock = 1 });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task StockAdjustmentAndFilteringWork()
    {
        var product = await Create("Keyboard", 2);
        await Create("Monitor", 1);
        var response = await _client.PatchAsJsonAsync($"/api/products/{product.Id}/stock", new { change = -2 });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, (await response.Content.ReadFromJsonAsync<Product>())!.Stock);

        var rejected = await _client.PatchAsJsonAsync($"/api/products/{product.Id}/stock", new { change = -1 });
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        var zero = await _client.PatchAsJsonAsync($"/api/products/{product.Id}/stock", new { change = 0 });
        Assert.Equal(HttpStatusCode.BadRequest, zero.StatusCode);

        var available = await _client.GetFromJsonAsync<List<Product>>("/api/products?inStockOnly=true");
        Assert.Equal("Monitor", Assert.Single(available!).Name);
    }

    [Fact]
    public async Task UnknownProductReturnsNotFound()
    {
        var id = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/products/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await _client.PatchAsJsonAsync($"/api/products/{id}/stock", new { change = 1 })).StatusCode);
    }

    [Fact]
    public async Task ConcurrentStockDecreasesNeverGoNegative()
    {
        var product = await Create(stock: 5);
        var store = _app.Services.GetRequiredService<ProductStore>();
        var results = await Task.WhenAll(Enumerable.Range(0, 20)
            .Select(_ => Task.Run(() => store.Adjust(product.Id, -1))));
        Assert.Equal(5, results.Count(r => r.IsSuccess));
        Assert.Equal(0, store.Find(product.Id)!.Stock);
    }

    private sealed record Ping : IQuery<string>;

    private sealed class PingHandler(List<string> trace) : IHandler<Ping, string>
    {
        public Task<string> HandleAsync(Ping request, CancellationToken ct)
        {
            trace.Add("handler");
            return Task.FromResult("pong");
        }
    }

    private sealed class TraceBehavior(string name, List<string> trace) : IPipelineBehavior<Ping, string>
    {
        public async Task<string> HandleAsync(Ping request, Func<Task<string>> next, CancellationToken ct)
        {
            trace.Add(name + ":before");
            var result = await next();
            trace.Add(name + ":after");
            return result;
        }
    }

    [Fact]
    public async Task PipelineRunsInRegistrationOrder()
    {
        var trace = new List<string>();
        await using var provider = new ServiceCollection()
            .AddSingleton(trace)
            .AddSingleton<IHandler<Ping, string>, PingHandler>()
            .AddSingleton<IPipelineBehavior<Ping, string>>(new TraceBehavior("outer", trace))
            .AddSingleton<IPipelineBehavior<Ping, string>>(new TraceBehavior("inner", trace))
            .BuildServiceProvider();

        Assert.Equal("pong", await new Mediator(provider).SendAsync(new Ping()));
        Assert.Equal(["outer:before", "inner:before", "handler", "inner:after", "outer:after"], trace);
    }

    [Fact]
    public async Task MissingHandlerAndCancellationAreDetected()
    {
        await using var empty = new ServiceCollection().BuildServiceProvider();
        await Assert.ThrowsAsync<InvalidOperationException>(() => new Mediator(empty).SendAsync(new Ping()));

        using var scope = _app.Services.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<Mediator>();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            mediator.SendAsync(new CreateProduct("Cancelled", 1, 1), cts.Token));
        Assert.Empty(_app.Services.GetRequiredService<ProductStore>().List(false));
    }
}
