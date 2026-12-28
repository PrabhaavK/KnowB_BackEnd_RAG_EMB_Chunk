using System.Diagnostics;
using KnowledgeBase.Application.Abstractions.Messaging;
using KnowledgeBase.Application.Abstractions.Operations;
using KnowledgeBase.Application.Abstractions.Security;
using KnowledgeBase.Application.Common;
using KnowledgeBase.Domain.Enums;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace KnowledgeBase.Application.Behaviors;

/// <summary>Commands implementing this are audited explicitly by their adapter (e.g. login).</summary>
public interface ISkipAudit;

public sealed class LoggingBehavior<TRequest, TResponse>(ILogger<LoggingBehavior<TRequest, TResponse>> logger)
    : IPipelineBehavior<TRequest, TResponse>
{
    public async Task<TResponse> Handle(TRequest request, Func<Task<TResponse>> next, CancellationToken ct)
    {
        var name = typeof(TRequest).Name;
        var sw = Stopwatch.StartNew();
        try
        {
            var response = await next();
            logger.LogDebug("Handled {Request} in {Elapsed} ms", name, sw.ElapsedMilliseconds);
            return response;
        }
        catch (Exception ex) when (ex is not (ValidationException or NotFoundException or ForbiddenException or ConflictException or OperationCanceledException))
        {
            // Request payloads are never logged (they may contain questions or document text).
            logger.LogWarning(ex, "Request {Request} failed after {Elapsed} ms", name, sw.ElapsedMilliseconds);
            throw;
        }
    }
}

public sealed class ValidationBehavior<TRequest, TResponse>(IServiceProvider services)
    : IPipelineBehavior<TRequest, TResponse>
{
    public Task<TResponse> Handle(TRequest request, Func<Task<TResponse>> next, CancellationToken ct)
    {
        var validators = services.GetServices<IValidator<TRequest>>();
        var failures = validators.SelectMany(v => v.Validate(request)).ToList();
        if (failures.Count > 0)
        {
            var errors = failures.GroupBy(f => f.Field)
                .ToDictionary(g => g.Key, g => g.Select(f => f.Message).Distinct().ToArray());
            throw new ValidationException(errors);
        }
        return next();
    }
}

/// <summary>Records actor, operation, project and outcome for every command. No payload content.</summary>
public sealed class AuditBehavior<TRequest, TResponse>(IAuditWriter audit, ICurrentUser user)
    : IPipelineBehavior<TRequest, TResponse>
{
    public async Task<TResponse> Handle(TRequest request, Func<Task<TResponse>> next, CancellationToken ct)
    {
        var isCommand = request is not null && request.GetType().GetInterfaces()
            .Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(ICommand<>));
        if (!isCommand || request is ISkipAudit) return await next();

        var action = typeof(TRequest).Name.Replace("Command", string.Empty);
        long? projectId = request is IProjectScoped scoped ? scoped.ProjectId : null;
        Guid? actor = user.IsAuthenticated ? user.UserId : null;
        try
        {
            var response = await next();
            await audit.WriteAsync(new AuditEntry(action, EntityOf(action), Key(projectId, response), AuditOutcome.Success, projectId, actor), CancellationToken.None);
            return response;
        }
        catch (ForbiddenException)
        {
            await audit.WriteAsync(new AuditEntry(action, EntityOf(action), Key(projectId, null), AuditOutcome.Denied, projectId, actor), CancellationToken.None);
            throw;
        }
        catch (Exception ex) when (ex is not (ValidationException or OperationCanceledException))
        {
            await audit.WriteAsync(new AuditEntry(action, EntityOf(action), Key(projectId, null), AuditOutcome.Failed, projectId, actor,
                new { error = ex.GetType().Name }), CancellationToken.None);
            throw;
        }
    }

    private static string EntityOf(string action)
    {
        string[] entities = ["Project", "Member", "Document", "Conversation", "Question", "Session", "Transcript", "Artifact",
            "Plan", "Task", "Assessment", "Attempt", "Gap", "Job", "User", "Role", "Preferences", "Profile", "Password"];
        return entities.FirstOrDefault(e => action.Contains(e, StringComparison.Ordinal)) ?? "Operation";
    }

    private static string Key(long? projectId, object? response) => response switch
    {
        long id => id.ToString(),
        IHasEntityKey k => k.EntityKey,
        _ => projectId?.ToString() ?? "-"
    };
}

/// <summary>Responses can expose the primary affected entity for the audit trail.</summary>
public interface IHasEntityKey
{
    string EntityKey { get; }
}
