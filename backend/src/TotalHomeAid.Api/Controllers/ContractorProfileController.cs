using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TotalHomeAid.Api.Contracts;
using TotalHomeAid.Api.Data;
using TotalHomeAid.Api.Infrastructure;

namespace TotalHomeAid.Api.Controllers;

[Authorize(Roles = Roles.Contractor)]
[Route("contractors/me")]
public sealed class ContractorProfileController(UserManager<AppUser> userManager, AppDbContext db) : ApiControllerBase(userManager)
{
    /// <summary>The services you offer. An empty list means first-time setup isn't done.</summary>
    [HttpGet("services")]
    public async Task<ActionResult<ContractorServicesResponse>> GetServices(CancellationToken ct)
    {
        var me = User.GetUserId();
        var services = await db.ContractorServices.Where(s => s.ContractorId == me)
            .Select(s => s.ServiceType).ToListAsync(ct);
        return new ContractorServicesResponse(services.Order().ToList());
    }

    [HttpPut("services")]
    public async Task<ActionResult<ContractorServicesResponse>> SetServices(ContractorServicesRequest request, CancellationToken ct)
    {
        var me = User.GetUserId();
        var wanted = request.Services.Distinct().ToHashSet();
        var current = await db.ContractorServices.Where(s => s.ContractorId == me).ToListAsync(ct);

        db.ContractorServices.RemoveRange(current.Where(s => !wanted.Contains(s.ServiceType)));
        db.ContractorServices.AddRange(wanted.Where(w => current.All(c => c.ServiceType != w))
            .Select(w => new ContractorService { ContractorId = me, ServiceType = w }));
        await db.SaveChangesAsync(ct);
        return new ContractorServicesResponse(wanted.Order().ToList());
    }
}
