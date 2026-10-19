using System.Threading.RateLimiting;

namespace CodyPlus.PL.Extensions;

public static class EmailConfirmationRateLimitExtensions
{
    public static IServiceCollection AddEmailConfirmationRateLimiting(this IServiceCollection services)
    {
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy("email-confirmation-resend", context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 10,
                    Window = TimeSpan.FromMinutes(10),
                    QueueLimit = 0
                }));
        });
        return services;
    }
}
