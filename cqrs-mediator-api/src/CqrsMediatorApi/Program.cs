using CqrsMediatorApi;

var app = Api.Build(args);
app.Run();

namespace CqrsMediatorApi
{
    public sealed record StockChange(int Change);

    public static class Api
    {
        public static WebApplication Build(string[] args)
        {
            var builder = WebApplication.CreateBuilder(args);
            var services = builder.Services;
            services.AddSingleton<ProductStore>();
            services.AddSingleton<RequestAudit>();
            services.AddScoped<Mediator>();

            services.AddScoped<IHandler<CreateProduct, Result<Product>>, CreateProductHandler>();
            services.AddScoped<IHandler<AdjustStock, Result<Product>>, AdjustStockHandler>();
            services.AddScoped<IHandler<GetProduct, Result<Product>>, GetProductHandler>();
            services.AddScoped<IHandler<ListProducts, Result<IReadOnlyList<Product>>>, ListProductsHandler>();

            // Registration order is pipeline order: audit first, then validation.
            services.AddScoped(typeof(IPipelineBehavior<,>), typeof(AuditBehavior<,>));
            services.AddScoped<IPipelineBehavior<CreateProduct, Result<Product>>, ValidationBehavior<CreateProduct, Product>>();
            services.AddScoped<IPipelineBehavior<AdjustStock, Result<Product>>, ValidationBehavior<AdjustStock, Product>>();

            var app = builder.Build();

            app.MapPost("/api/products", async (CreateProduct command, Mediator mediator, CancellationToken ct) =>
                ToHttp(await mediator.SendAsync(command, ct),
                    product => Results.Created($"/api/products/{product.Id}", product)));

            app.MapGet("/api/products/{id:guid}", async (Guid id, Mediator mediator, CancellationToken ct) =>
                ToHttp(await mediator.SendAsync(new GetProduct(id), ct)));

            app.MapGet("/api/products", async (bool? inStockOnly, Mediator mediator, CancellationToken ct) =>
                ToHttp(await mediator.SendAsync(new ListProducts(inStockOnly ?? false), ct)));

            app.MapPatch("/api/products/{id:guid}/stock", async (Guid id, StockChange body, Mediator mediator, CancellationToken ct) =>
                ToHttp(await mediator.SendAsync(new AdjustStock(id, body.Change), ct)));

            app.MapGet("/api/audit", (RequestAudit audit) => Results.Ok(audit.Snapshot()));

            return app;
        }

        private static IResult ToHttp<T>(Result<T> result, Func<T, IResult>? onSuccess = null)
        {
            if (result.Error is { } error)
            {
                int status = error.Kind switch
                {
                    ErrorKind.Validation => StatusCodes.Status400BadRequest,
                    ErrorKind.NotFound => StatusCodes.Status404NotFound,
                    ErrorKind.Conflict => StatusCodes.Status409Conflict,
                    _ => StatusCodes.Status500InternalServerError
                };
                return Results.Problem(title: error.Kind.ToString(), detail: error.Message, statusCode: status);
            }
            return onSuccess is null ? Results.Ok(result.Value) : onSuccess(result.Value!);
        }
    }
}
