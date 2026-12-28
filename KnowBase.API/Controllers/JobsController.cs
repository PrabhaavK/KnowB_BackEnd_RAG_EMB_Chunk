using System.Security.Claims;
using KnowledgeBase.Application.Abstractions;
using KnowledgeBase.Domain.Constants;
using KnowledgeBase.Domain.Entities;
using KnowBase.API.Contracts.Jobs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace KnowBase.API.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/jobs")]
public sealed class JobsController(
    IJobStore jobStore,
    IClock clock) : ControllerBase
{
    [HttpGet("{id:guid}")]
    [ProducesResponseType<JobStatusResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<JobStatusResponse>> GetStatus(
        Guid id,
        CancellationToken ct)
    {
        var job = await jobStore.GetAsync(id, ct);
        if (job is null)
        {
            return NotFound();
        }
        if (!CanManage(job))
        {
            return Forbid();
        }

        return Ok(JobStatusResponse.From(job));
    }

    [HttpPost("{id:guid}/retry")]
    [ProducesResponseType<JobStatusResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<JobStatusResponse>> Retry(
        Guid id,
        CancellationToken ct)
    {
        var job = await jobStore.GetAsync(id, ct);
        if (job is null)
        {
            return NotFound();
        }
        if (!CanManage(job))
        {
            return Forbid();
        }
        if (!await jobStore.RetryAsync(id, clock.UtcNow, ct))
        {
            return Conflict(new ProblemDetails
            {
                Title = "Job cannot be retried",
                Detail = "Only failed jobs can be retried."
            });
        }

        var updatedJob = await jobStore.GetAsync(id, ct);
        if (updatedJob is null)
        {
            return NotFound();
        }

        return Ok(JobStatusResponse.From(updatedJob));
    }

    [HttpPost("{id:guid}/cancel")]
    [ProducesResponseType<JobStatusResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<JobStatusResponse>> Cancel(
        Guid id,
        CancellationToken ct)
    {
        var job = await jobStore.GetAsync(id, ct);
        if (job is null)
        {
            return NotFound();
        }
        if (!CanManage(job))
        {
            return Forbid();
        }
        if (!await jobStore.CancelAsync(id, clock.UtcNow, ct))
        {
            return Conflict(new ProblemDetails
            {
                Title = "Job cannot be cancelled",
                Detail = "Only queued, retrying, or running jobs can be cancelled."
            });
        }

        var updatedJob = await jobStore.GetAsync(id, ct);
        if (updatedJob is null)
        {
            return NotFound();
        }

        return Ok(JobStatusResponse.From(updatedJob));
    }

    private bool CanManage(BackgroundJob job)
    {
        if (User.IsInRole(RoleNames.Admin))
        {
            return true;
        }

        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return int.TryParse(userId, out var currentUserId)
            && currentUserId == job.CreatedByUserId;
    }
}
