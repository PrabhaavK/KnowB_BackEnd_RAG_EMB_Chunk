using KnowledgeBase.Application.Abstractions;
using KnowledgeBase.Domain.Constants;
using KnowledgeBase.Domain.Enums;
using KnowBase.API.Contracts.Jobs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace KnowBase.API.Controllers;

[ApiController]
[Authorize(Roles = RoleNames.Admin)]
[Route("api/v1/admin/jobs")]
public sealed class AdminJobsController(IJobStore jobStore) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<JobStatusResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyList<JobStatusResponse>>> List(
        [FromQuery] string? status,
        [FromQuery(Name = "project")] Guid? projectId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken ct = default)
    {
        if (page < 1 || pageSize < 1 || pageSize > 100
            || page > int.MaxValue / pageSize)
        {
            return BadRequest(new ProblemDetails
            {
                Title = "Invalid pagination",
                Detail = "Page must be positive and pageSize must be between 1 and 100."
            });
        }

        BackgroundJobStatus? parsedStatus = null;
        if (status is not null)
        {
            if (!Enum.TryParse<BackgroundJobStatus>(status, ignoreCase: true, out var value)
                || !Enum.IsDefined(typeof(BackgroundJobStatus), value))
            {
                return BadRequest(new ProblemDetails
                {
                    Title = "Invalid job status",
                    Detail = "The status filter is not a recognized job status."
                });
            }

            parsedStatus = value;
        }

        var jobs = await jobStore.ListAsync(
            parsedStatus,
            projectId,
            (page - 1) * pageSize,
            pageSize,
            ct);
        return Ok(jobs.Select(JobStatusResponse.From).ToArray());
    }
}
