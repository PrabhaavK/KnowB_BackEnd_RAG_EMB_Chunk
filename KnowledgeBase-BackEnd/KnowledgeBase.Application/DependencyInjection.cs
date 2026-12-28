using System.Reflection;
using KnowledgeBase.Application.Abstractions.Messaging;
using KnowledgeBase.Application.Abstractions.Operations;
using KnowledgeBase.Application.Behaviors;
using KnowledgeBase.Application.Common;
using KnowledgeBase.Application.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KnowledgeBase.Application;

public static class DependencyInjection
{
    /// <summary>Registers handlers, dispatcher, validators and behaviors. No concrete external clients.</summary>
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        var assembly = Assembly.GetExecutingAssembly();

        services.AddScoped<IDispatcher, Dispatcher>();
        services.AddSingleton<IClock, SystemClock>();
        services.AddScoped<ICorrelationContext, CorrelationContext>();

        foreach (var type in assembly.GetTypes().Where(t => t is { IsClass: true, IsAbstract: false, IsGenericTypeDefinition: false }))
        {
            foreach (var itf in type.GetInterfaces().Where(i => i.IsGenericType))
            {
                var def = itf.GetGenericTypeDefinition();
                if (def == typeof(IRequestHandler<,>) || def == typeof(IValidator<>))
                    services.AddScoped(itf, type);
            }
        }

        // Order = outermost first.
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(LoggingBehavior<,>));
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(AuditBehavior<,>));
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));

        services.AddScoped<JobScheduler>();
        services.AddScoped<TextDocumentWriter>();
        services.AddScoped<CitationBuilder>();
        services.AddScoped<Features.Workflows.WorkflowLauncher>();
        return services;
    }
}
