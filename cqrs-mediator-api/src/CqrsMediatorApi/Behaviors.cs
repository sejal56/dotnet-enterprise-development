using System.Collections.Concurrent;

namespace CqrsMediatorApi;

public sealed class ValidationBehavior<TRequest, T> : IPipelineBehavior<TRequest, Result<T>>
{
    public Task<Result<T>> HandleAsync(TRequest request, Func<Task<Result<T>>> next, CancellationToken ct)
    {
        if (request is IValidatable validatable && validatable.Validate() is { } message)
            return Task.FromResult(Result<T>.Fail(ErrorKind.Validation, message));
        return next();
    }
}

public sealed class RequestAudit
{
    private readonly ConcurrentDictionary<string, int> _counts = new();

    public void Record(string name) => _counts.AddOrUpdate(name, 1, (_, count) => count + 1);
    public IReadOnlyDictionary<string, int> Snapshot() => new Dictionary<string, int>(_counts);
}

public sealed class AuditBehavior<TRequest, TResponse>(RequestAudit audit) : IPipelineBehavior<TRequest, TResponse>
{
    public Task<TResponse> HandleAsync(TRequest request, Func<Task<TResponse>> next, CancellationToken ct)
    {
        audit.Record(typeof(TRequest).Name);
        return next();
    }
}
