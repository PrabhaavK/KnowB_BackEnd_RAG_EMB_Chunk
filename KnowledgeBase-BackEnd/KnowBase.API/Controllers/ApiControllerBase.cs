using Asp.Versioning;
using KnowledgeBase.Application.Abstractions.Messaging;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace KnowBase.API.Controllers;

/// <summary>
/// Thin transport layer: maps HTTP requests to typed commands/queries; the Application layer owns every decision
/// (authorization per project, validation, business rules).
/// <para>Routes are versioned in the URL (<c>/api/v1/...</c>). Errors are RFC 7807 <c>application/problem+json</c>
/// with a stable <c>code</c> and the request <c>correlationId</c>.</para>
/// </summary>
[ApiController]
[Authorize]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}")]
[Produces("application/json")]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized, "application/problem+json")]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests, "application/problem+json")]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")]
public abstract class ApiControllerBase : ControllerBase
{
    protected IDispatcher Dispatcher => HttpContext.RequestServices.GetRequiredService<IDispatcher>();

    protected Task<T> Send<T>(IRequest<T> request) => Dispatcher.Send(request, HttpContext.RequestAborted);
}
