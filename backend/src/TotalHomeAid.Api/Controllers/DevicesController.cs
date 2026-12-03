using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TotalHomeAid.Api.Contracts;
using TotalHomeAid.Api.Data;
using TotalHomeAid.Api.Infrastructure;

namespace TotalHomeAid.Api.Controllers;

/// <summary>Push tokens (FCM on Android, APNs on iOS). A token is tied to the sign-in that registered it.</summary>
[Authorize]
[Route("users/me/devices")]
public sealed class DevicesController(UserManager<AppUser> userManager, AppDbContext db, TimeProvider time) : ApiControllerBase(userManager)
{
    [HttpGet]
    public async Task<ActionResult<List<DeviceResponse>>> List(CancellationToken ct)
    {
        var me = User.GetUserId();
        var session = User.GetSessionId();
        return await db.DeviceTokens.AsNoTracking()
            .Where(d => d.UserId == me && d.Session.RevokedAt == null)
            .OrderByDescending(d => d.LastSeenAt)
            .Select(d => new DeviceResponse(d.Id, d.Platform, d.CreatedAt, d.LastSeenAt, d.SessionId == session))
            .ToListAsync(ct);
    }

    /// <summary>Registers this device's push token (call after the user allows notifications, and when the token changes).</summary>
    [HttpPut]
    public async Task<ActionResult<DeviceResponse>> Register(RegisterDeviceRequest request, CancellationToken ct)
    {
        var me = User.GetUserId();
        var session = User.GetSessionId()!.Value;
        var now = time.GetUtcNow();

        // A token belongs to one app install; if someone else signed in on it before, it moves to this user.
        var device = await db.DeviceTokens.SingleOrDefaultAsync(d => d.Token == request.Token, ct);
        if (device is null)
        {
            device = new DeviceToken { Id = Guid.CreateVersion7(), Token = request.Token, CreatedAt = now };
            db.DeviceTokens.Add(device);
        }
        device.UserId = me;
        device.SessionId = session;
        device.Platform = request.Platform!.Value;
        device.LastSeenAt = now;
        await db.SaveChangesAsync(ct);
        return new DeviceResponse(device.Id, device.Platform, device.CreatedAt, device.LastSeenAt, true);
    }

    /// <summary>Stops pushes to a device (notifications turned off).</summary>
    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Remove(Guid id, CancellationToken ct)
    {
        var me = User.GetUserId();
        var deleted = await db.DeviceTokens.Where(d => d.Id == id && d.UserId == me).ExecuteDeleteAsync(ct);
        return deleted > 0 ? NoContent() : ApiProblem(StatusCodes.Status404NotFound, "Device not found");
    }
}
