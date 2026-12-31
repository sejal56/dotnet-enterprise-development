using System.Collections.Concurrent;

namespace CqrsMediatorApi;

public enum ErrorKind { Validation, NotFound, Conflict }

public sealed record Error(ErrorKind Kind, string Message);

/// <summary>Expected business failures are returned as values instead of thrown.</summary>
public sealed record Result<T>
{
    public T? Value { get; }
    public Error? Error { get; }
    public bool IsSuccess => Error is null;

    private Result(T? value, Error? error) { Value = value; Error = error; }
    public static Result<T> Ok(T value) => new(value, null);
    public static Result<T> Fail(ErrorKind kind, string message) => new(default, new Error(kind, message));
}

public sealed record Product(Guid Id, string Name, decimal Price, int Stock);

public sealed record CreateProduct(string? Name, decimal Price, int Stock) : ICommand<Result<Product>>, IValidatable
{
    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(Name) || Name.Trim().Length > 100)
            return "Name is required and must be at most 100 characters.";
        if (Price <= 0) return "Price must be greater than zero.";
        if (Stock < 0) return "Stock cannot be negative.";
        return null;
    }
}
public sealed record AdjustStock(Guid Id, int Change) : ICommand<Result<Product>>, IValidatable
{
    public string? Validate() => Change == 0 ? "Change must not be zero." : null;
}
public sealed record GetProduct(Guid Id) : IQuery<Result<Product>>;
public sealed record ListProducts(bool InStockOnly = false) : IQuery<Result<IReadOnlyList<Product>>>;

public interface IValidatable
{
    string? Validate();
}

public sealed class ProductStore
{
    private readonly ConcurrentDictionary<Guid, Product> _products = new();
    private readonly object _gate = new();

    public Result<Product> Add(string name, decimal price, int stock)
    {
        lock (_gate)
        {
            if (_products.Values.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
                return Result<Product>.Fail(ErrorKind.Conflict, $"A product named '{name}' already exists.");
            var product = new Product(Guid.NewGuid(), name, price, stock);
            _products[product.Id] = product;
            return Result<Product>.Ok(product);
        }
    }

    public Result<Product> Adjust(Guid id, int change)
    {
        lock (_gate)
        {
            if (!_products.TryGetValue(id, out var product))
                return Result<Product>.Fail(ErrorKind.NotFound, $"Product {id} was not found.");
            long stock = (long)product.Stock + change;
            if (stock < 0 || stock > int.MaxValue)
                return Result<Product>.Fail(ErrorKind.Conflict, "Stock change would put stock outside the allowed range.");
            var updated = product with { Stock = (int)stock };
            _products[id] = updated;
            return Result<Product>.Ok(updated);
        }
    }

    public Product? Find(Guid id) => _products.GetValueOrDefault(id);

    public IReadOnlyList<Product> List(bool inStockOnly) =>
        _products.Values.Where(p => !inStockOnly || p.Stock > 0)
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
}

public sealed class CreateProductHandler(ProductStore store) : IHandler<CreateProduct, Result<Product>>
{
    public Task<Result<Product>> HandleAsync(CreateProduct request, CancellationToken ct) =>
        Task.FromResult(store.Add(request.Name!.Trim(), request.Price, request.Stock));
}

public sealed class AdjustStockHandler(ProductStore store) : IHandler<AdjustStock, Result<Product>>
{
    public Task<Result<Product>> HandleAsync(AdjustStock request, CancellationToken ct) =>
        Task.FromResult(store.Adjust(request.Id, request.Change));
}

public sealed class GetProductHandler(ProductStore store) : IHandler<GetProduct, Result<Product>>
{
    public Task<Result<Product>> HandleAsync(GetProduct request, CancellationToken ct)
    {
        var product = store.Find(request.Id);
        return Task.FromResult(product is null
            ? Result<Product>.Fail(ErrorKind.NotFound, $"Product {request.Id} was not found.")
            : Result<Product>.Ok(product));
    }
}

public sealed class ListProductsHandler(ProductStore store) : IHandler<ListProducts, Result<IReadOnlyList<Product>>>
{
    public Task<Result<IReadOnlyList<Product>>> HandleAsync(ListProducts request, CancellationToken ct) =>
        Task.FromResult(Result<IReadOnlyList<Product>>.Ok(store.List(request.InStockOnly)));
}
