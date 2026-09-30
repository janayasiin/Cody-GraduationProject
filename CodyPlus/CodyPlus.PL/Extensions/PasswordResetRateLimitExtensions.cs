using System.Threading.RateLimiting;

namespace CodyPlus.PL.Extensions;

public static class PasswordResetRateLimitExtensions
{
    public static IServiceCollection AddPasswordResetRateLimiting(this IServiceCollection services)
    {
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            // Shared across the four reset routes; existing authentication routes have no new policy.
            options.AddPolicy("password-reset", context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 20,
                    Window = TimeSpan.FromMinutes(10),
                    QueueLimit = 0
                }));
        });
        return services;
    }
}
