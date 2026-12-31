namespace CqrsMediatorApi;

// Commands change state; queries only read it.
public interface IRequest<TResponse>;
public interface ICommand<TResponse> : IRequest<TResponse>;
public interface IQuery<TResponse> : IRequest<TResponse>;

public interface IHandler<in TRequest, TResponse> where TRequest : IRequest<TResponse>
{
    Task<TResponse> HandleAsync(TRequest request, CancellationToken cancellationToken);
}

public interface IPipelineBehavior<TRequest, TResponse>
{
    Task<TResponse> HandleAsync(TRequest request, Func<Task<TResponse>> next, CancellationToken cancellationToken);
}

/// <summary>Dispatches each request to exactly one handler through an ordered pipeline.</summary>
public sealed class Mediator(IServiceProvider services)
{
    public Task<TResponse> SendAsync<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var wrapperType = typeof(Dispatcher<,>).MakeGenericType(request.GetType(), typeof(TResponse));
        var dispatcher = (IDispatcher<TResponse>)Activator.CreateInstance(wrapperType)!;
        return dispatcher.DispatchAsync(services, request, cancellationToken);
    }

    private interface IDispatcher<TResponse>
    {
        Task<TResponse> DispatchAsync(IServiceProvider services, object request, CancellationToken cancellationToken);
    }

    private sealed class Dispatcher<TRequest, TResponse> : IDispatcher<TResponse>
        where TRequest : IRequest<TResponse>
    {
        public Task<TResponse> DispatchAsync(IServiceProvider services, object request, CancellationToken cancellationToken)
        {
            var typed = (TRequest)request;
            var handlers = services.GetServices<IHandler<TRequest, TResponse>>().ToList();
            if (handlers.Count != 1)
                throw new InvalidOperationException(
                    $"Expected exactly one handler for {typeof(TRequest).Name}, found {handlers.Count}.");

            Func<Task<TResponse>> pipeline = () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return handlers[0].HandleAsync(typed, cancellationToken);
            };

            foreach (var behavior in services.GetServices<IPipelineBehavior<TRequest, TResponse>>().Reverse())
            {
                var next = pipeline;
                pipeline = () => behavior.HandleAsync(typed, next, cancellationToken);
            }
            return pipeline();
        }
    }
}
