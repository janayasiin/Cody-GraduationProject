using System.Threading.RateLimiting;

namespace CodyPlus.PL.Extensions;

public static class AuthenticationRateLimitExtensions
{
    public const string LoginPolicy = "authentication-login";
    public const string RegisterPolicy = "authentication-register";

    public static IServiceCollection AddAuthenticationRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        var settings = configuration.GetSection("AuthenticationRateLimits");
        var loginLimit = settings.GetValue("LoginPermitLimit", 120);
        var loginMinutes = settings.GetValue("LoginWindowMinutes", 1);
        var registerLimit = settings.GetValue("RegisterPermitLimit", 60);
        var registerMinutes = settings.GetValue("RegisterWindowMinutes", 10);
        if (loginLimit <= 0 || registerLimit <= 0 || loginMinutes <= 0 || registerMinutes <= 0)
        {
            throw new InvalidOperationException("AuthenticationRateLimits permits and window minutes must be positive.");
        }
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(LoginPolicy, context => RateLimitPartition.GetFixedWindowLimiter(
                GetClientIp(context), _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = loginLimit,
                    Window = TimeSpan.FromMinutes(loginMinutes),
                    QueueLimit = 0
                }));
            options.AddPolicy(RegisterPolicy, context => RateLimitPartition.GetFixedWindowLimiter(
                GetClientIp(context), _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = registerLimit,
                    Window = TimeSpan.FromMinutes(registerMinutes),
                    QueueLimit = 0
                }));
        });
        return services;
    }

    private static string GetClientIp(HttpContext context)
    {
        // Never read X-Forwarded-For/Forwarded here. Only the server (or explicitly
        // trusted proxy middleware, if configured later) may establish this value.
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
