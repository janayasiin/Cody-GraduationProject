using System.Threading.RateLimiting;

namespace CodyPlus.PL.Extensions;

public static class PuzzleExtensions
{
    public static IServiceCollection AddPuzzleRateLimiting(this IServiceCollection services)
    {
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            // Existing middleware runs before authentication, so follow its per-IP convention.
            options.AddPolicy("puzzle-submissions", context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
        });
        return services;
    }

}
