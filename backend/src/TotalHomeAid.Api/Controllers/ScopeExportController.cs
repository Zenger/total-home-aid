using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TotalHomeAid.Api.Data;
using TotalHomeAid.Api.Infrastructure;
using TotalHomeAid.Api.Jobs;

namespace TotalHomeAid.Api.Controllers;

[Authorize]
public sealed class ScopeExportController(UserManager<AppUser> userManager, JobAccess access) : ApiControllerBase(userManager)
{
    /// <summary>The job scope as a PDF. Contractors only see the address once their quote is accepted.</summary>
    [HttpGet("jobs/{id:guid}/scope.pdf")]
    [Produces("application/pdf")]
    public async Task<IActionResult> Export(Guid id, CancellationToken ct)
    {
        var me = User.GetUserId();
        var job = await access.Jobs.AsNoTracking().SingleOrDefaultAsync(j => j.Id == id, ct);
        if (job is null) return JobNotFound();

        bool showAddress;
        if (job.CustomerId == me) showAddress = true;
        else if (User.IsInRole(Roles.Contractor) && await access.CanContractorViewAsync(id, me, ct))
            showAddress = await access.IsAddressSharedWithAsync(job, me, ct);
        else return JobNotFound();

        var response = JobMapper.ToResponse(job, showAddress);
        var pdf = ScopePdf.Render(response, JobMapper.ToResponse(job.Acceptance));
        return File(pdf, "application/pdf", $"scope-{job.Id}.pdf");
    }

    private ObjectResult JobNotFound() => ApiProblem(StatusCodes.Status404NotFound, "Job not found");
}
