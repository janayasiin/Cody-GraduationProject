using Microsoft.AspNetCore.Authorization;

namespace CodyPlus.PL.Extensions;

// Temporary checks, mapped only in Development. Remove when real protected endpoints exist.
public static class AuthenticationVerificationExtensions
{
    public static void MapAuthenticationVerificationEndpoints(this WebApplication app)
    {
        if (!app.Environment.IsDevelopment()) return;

        app.MapGet("/api/auth-check/authenticated", [Authorize] () => Results.Ok(new { message = "Authenticated." }))
            .WithTags("Temporary authentication checks");
        app.MapGet("/api/auth-check/admin", [Authorize(Roles = "Admin")] () => Results.Ok(new { message = "Admin authorized." }))
            .WithTags("Temporary authentication checks");
    }
}
