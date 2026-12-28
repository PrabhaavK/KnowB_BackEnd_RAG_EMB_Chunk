using KnowledgeBase.Application.Abstractions.AI;
using KnowledgeBase.Application.Abstractions.Documents;
using KnowledgeBase.Application.Abstractions.Operations;
using KnowledgeBase.Application.Common;
using KnowledgeBase.Domain.Exceptions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Serilog.Context;

namespace KnowBase.API.Middleware;

/// <summary>Accepts or creates X-Correlation-Id and flows it to logs, audit records and responses.</summary>
public sealed class CorrelationIdMiddleware(RequestDelegate next)
{
    public const string Header = "X-Correlation-Id";

    public async Task InvokeAsync(HttpContext context, ICorrelationContext correlation)
    {
        var id = Guid.TryParse(context.Request.Headers[Header], out var incoming) ? incoming : Guid.NewGuid();
        correlation.CorrelationId = id;
        context.Response.Headers[Header] = id.ToString();
        using (LogContext.PushProperty("CorrelationId", id))
            await next(context);
    }
}

/// <summary>Maps exceptions to RFC 7807 ProblemDetails with a stable "code"; never leaks internals.</summary>
public sealed class ExceptionMiddleware(RequestDelegate next, ILogger<ExceptionMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // Client disconnected (e.g. stopped a chat stream). Nothing to write.
        }
        catch (Exception ex)
        {
            if (context.Response.HasStarted)
            {
                logger.LogWarning(ex, "Exception after the response started");
                return;
            }
            var (status, code, title, errors) = Map(ex);
            if (status >= 500) logger.LogError(ex, "Unhandled exception");
            else logger.LogInformation("Request failed with {Status} {Code}", status, code);

            var problem = new ProblemDetails
            {
                Status = status,
                Title = title,
                Type = $"https://httpstatuses.io/{status}",
                Instance = context.Request.Path
            };
            problem.Extensions["code"] = code;
            problem.Extensions["correlationId"] = context.Response.Headers[CorrelationIdMiddleware.Header].ToString();
            if (errors is not null) problem.Extensions["errors"] = errors;

            context.Response.StatusCode = status;
            context.Response.ContentType = "application/problem+json";
            await context.Response.WriteAsJsonAsync(problem, (System.Text.Json.JsonSerializerOptions?)null, "application/problem+json");
        }
    }

    private static (int Status, string Code, string Title, IReadOnlyDictionary<string, string[]>? Errors) Map(Exception ex) => ex switch
    {
        ValidationException v => (400, "validation_failed", v.Message, v.Errors),
        AuthenticationFailedException a => (401, a.Code, a.Message, null),
        ForbiddenException f => (403, "forbidden", f.Message, null),
        NotFoundException n => (404, "not_found", n.Message, null),
        ConflictException c => (409, "conflict", c.Message, null),
        DbUpdateConcurrencyException => (409, "concurrency_conflict", "The record was changed by someone else. Reload and try again.", null),
        DomainRuleException d => (422, "rule_violation", d.Message, null),
        UnsupportedDocumentException u => (422, u.Code, u.Message, null),
        AiProviderException ai => (503, ai.Code, KnowledgeBase.Application.Features.Chat.ChatFailureText.For(ai.Code), null),
        BadHttpRequestException b => (b.StatusCode, "bad_request", "The request was malformed or too large.", null),
        _ => (500, "server_error", "An unexpected error occurred. Use the correlation id when reporting it.", null)
    };
}
