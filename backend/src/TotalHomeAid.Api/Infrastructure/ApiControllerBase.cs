using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using TotalHomeAid.Api.Data;

namespace TotalHomeAid.Api.Infrastructure;

[ApiController]
public abstract class ApiControllerBase(UserManager<AppUser> userManager) : ControllerBase
{
    protected UserManager<AppUser> Users { get; } = userManager;

    protected Task<AppUser?> CurrentUserAsync() => Users.FindByIdAsync(User.GetUserId().ToString());

    protected ObjectResult ApiProblem(int status, string title, string? detail = null) =>
        Problem(detail: detail, statusCode: status, title: title);

    protected ActionResult FieldError(string field, string message)
    {
        ModelState.AddModelError(field, message);
        return ValidationProblem();
    }

    /// <summary>Turns Identity errors into a 409 (email taken) or per-field validation problem.</summary>
    protected ActionResult IdentityFailure(IdentityResult result, string passwordField = "password")
    {
        if (result.Errors.Any(e => e.Code is "DuplicateEmail" or "DuplicateUserName"))
        {
            return ApiProblem(StatusCodes.Status409Conflict, "Email already in use", "An account with this email already exists.");
        }

        foreach (var error in result.Errors)
        {
            var field = error.Code switch
            {
                "PasswordMismatch" => "currentPassword",
                _ when error.Code.StartsWith("Password", StringComparison.Ordinal) => passwordField,
                "InvalidEmail" or "InvalidUserName" => "email",
                "InvalidToken" => "token",
                _ => "",
            };
            ModelState.AddModelError(field, error.Description);
        }
        return ValidationProblem();
    }

    protected ActionResult LockedOut(AppUser user)
    {
        if (user.LockoutEnd is { } end)
        {
            var seconds = (int)Math.Ceiling((end - DateTimeOffset.UtcNow).TotalSeconds);
            if (seconds > 0) Response.Headers.RetryAfter = seconds.ToString();
        }
        return ApiProblem(StatusCodes.Status429TooManyRequests, "Account temporarily locked",
            "Too many failed attempts. Try again later or reset your password.");
    }

    protected ActionResult AccountDisabled() =>
        ApiProblem(StatusCodes.Status403Forbidden, "Account disabled", "This account has been disabled. Contact support.");
}
