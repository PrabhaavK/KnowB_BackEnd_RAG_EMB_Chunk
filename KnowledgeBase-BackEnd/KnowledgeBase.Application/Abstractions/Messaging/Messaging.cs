using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;

namespace KnowledgeBase.Application.Abstractions.Messaging;

/// <summary>Marker for a request returning <typeparamref name="TResponse"/>.</summary>
public interface IRequest<TResponse>;

/// <summary>State-changing use case.</summary>
public interface ICommand<TResponse> : IRequest<TResponse>;

/// <summary>Read-only use case. Queries must not mutate business state.</summary>
public interface IQuery<TResponse> : IRequest<TResponse>;

/// <summary>Requests scoped to a project expose the id for audit/logging.</summary>
public interface IProjectScoped
{
    long ProjectId { get; }
}

public interface IRequestHandler<in TRequest, TResponse> where TRequest : IRequest<TResponse>
{
    Task<TResponse> Handle(TRequest request, CancellationToken ct);
}

public interface ICommandHandler<in TCommand, TResponse> : IRequestHandler<TCommand, TResponse>
    where TCommand : ICommand<TResponse>;

public interface IQueryHandler<in TQuery, TResponse> : IRequestHandler<TQuery, TResponse>
    where TQuery : IQuery<TResponse>;

/// <summary>Cross-cutting step executed before the handler (validation, logging, audit).</summary>
public interface IPipelineBehavior<in TRequest, TResponse>
{
    Task<TResponse> Handle(TRequest request, Func<Task<TResponse>> next, CancellationToken ct);
}

public interface IDispatcher
{
    Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken ct = default);
}

/// <summary>Unit type for commands without a meaningful result.</summary>
public readonly record struct Unit
{
    public static readonly Unit Value = new();
}

internal abstract class RequestHandlerWrapper<TResponse>
{
    public abstract Task<TResponse> Handle(object request, IServiceProvider services, CancellationToken ct);
}

internal sealed class RequestHandlerWrapperImpl<TRequest, TResponse> : RequestHandlerWrapper<TResponse>
    where TRequest : IRequest<TResponse>
{
    public override Task<TResponse> Handle(object request, IServiceProvider services, CancellationToken ct)
    {
        var typed = (TRequest)request;
        var handler = services.GetRequiredService<IRequestHandler<TRequest, TResponse>>();
        Func<Task<TResponse>> next = () => handler.Handle(typed, ct);

        // First registered behavior runs outermost.
        foreach (var behavior in services.GetServices<IPipelineBehavior<TRequest, TResponse>>().Reverse())
        {
            var inner = next;
            var b = behavior;
            next = () => b.Handle(typed, inner, ct);
        }
        return next();
    }
}

/// <summary>DI-based dispatcher (no commercial mediator dependency).</summary>
public sealed class Dispatcher(IServiceProvider services) : IDispatcher
{
    private static readonly ConcurrentDictionary<(Type, Type), object> Wrappers = new();

    public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var wrapper = (RequestHandlerWrapper<TResponse>)Wrappers.GetOrAdd((request.GetType(), typeof(TResponse)),
            key => Activator.CreateInstance(typeof(RequestHandlerWrapperImpl<,>).MakeGenericType(key.Item1, key.Item2))!);
        return wrapper.Handle(request, services, ct);
    }
}
