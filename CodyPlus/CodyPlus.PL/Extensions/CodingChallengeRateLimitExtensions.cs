using System.Threading.RateLimiting;

namespace CodyPlus.PL.Extensions;

public static class CodingChallengeRateLimitExtensions
{
    public const string RunPolicy = "coding-challenge-run";
    public const string EvaluatePolicy = "coding-challenge-evaluate";
    public const string HintPolicy = "coding-challenge-hint";

    public static IServiceCollection AddCodingChallengeRateLimiting(this IServiceCollection services,
        IConfiguration configuration)
    {
        var settings = configuration.GetSection("CodingChallengeRateLimits");
        var runLimit = settings.GetValue("RunPermitLimit", 60);
        var evaluateLimit = settings.GetValue("EvaluatePermitLimit", 30);
        var hintLimit = settings.GetValue("HintPermitLimit", 30);
        var windowMinutes = settings.GetValue("WindowMinutes", 1);
        if (runLimit <= 0 || evaluateLimit <= 0 || hintLimit <= 0 || windowMinutes <= 0)
        {
            throw new InvalidOperationException("CodingChallengeRateLimits values must be positive.");
        }
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(RunPolicy, context => RateLimitPartition.GetFixedWindowLimiter(
                GetClientIp(context), _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = runLimit, Window = TimeSpan.FromMinutes(windowMinutes), QueueLimit = 0
                }));
            options.AddPolicy(EvaluatePolicy, context => RateLimitPartition.GetFixedWindowLimiter(
                GetClientIp(context), _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = evaluateLimit, Window = TimeSpan.FromMinutes(windowMinutes), QueueLimit = 0
                }));
            options.AddPolicy(HintPolicy, context => RateLimitPartition.GetFixedWindowLimiter(
                GetClientIp(context), _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = hintLimit, Window = TimeSpan.FromMinutes(windowMinutes), QueueLimit = 0
                }));
        });
        return services;
    }

    private static string GetClientIp(HttpContext context)
    {
        // Do not trust forwarded headers here; only use the socket peer established by the server.
        var address = context.Connection.RemoteIpAddress;
        if (address == null)
        {
            return "unknown";
        }
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }
        return address.ToString();
    }
}
