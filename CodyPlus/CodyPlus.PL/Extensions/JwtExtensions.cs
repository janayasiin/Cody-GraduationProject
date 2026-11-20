using CodyPlus.BLL.Services.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using CodyPlus.DAL.Models;
using Microsoft.AspNetCore.Identity;
using System.IdentityModel.Tokens.Jwt;

namespace CodyPlus.PL.Extensions;

public static class JwtExtensions
{
    public static IServiceCollection AddJwtAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection("Jwt");
        var settings = section.Get<JwtOptions>() ?? throw new InvalidOperationException("Jwt configuration is required.");
        byte[] key;
        try { key = Convert.FromBase64String(settings.Key); }
        catch (FormatException) { throw new InvalidOperationException("Jwt:Key must be a Base64-encoded random signing key."); }

        if (key.Length < 32 || string.IsNullOrWhiteSpace(settings.Issuer)
            || string.IsNullOrWhiteSpace(settings.Audience) || settings.AccessTokenMinutes is < 1 or > 60
            || settings.RefreshTokenDays is < 1 or > 90)
        {
            throw new InvalidOperationException(
                "Jwt requires Issuer, Audience, a key of at least 32 random bytes, AccessTokenMinutes (1-60), and RefreshTokenDays (1-90).");
        }

        services.Configure<JwtOptions>(section);
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
        {
            options.MapInboundClaims = false;
            options.IncludeErrorDetails = false;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                RequireSignedTokens = true,
                RequireExpirationTime = true,
                ValidIssuer = settings.Issuer,
                ValidAudience = settings.Audience,
                IssuerSigningKey = new SymmetricSecurityKey(key),
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                ClockSkew = TimeSpan.FromSeconds(30),
                NameClaimType = "sub",
                RoleClaimType = "role"
            };
            options.Events = new JwtBearerEvents
            {
                OnTokenValidated = async context =>
                {
                    var id = context.Principal?.FindFirst(JwtRegisteredClaimNames.Sub)?.Value;
                    var manager = context.HttpContext.RequestServices.GetRequiredService<UserManager<ApplicationUser>>();
                    var user = string.IsNullOrWhiteSpace(id) ? null : await manager.FindByIdAsync(id);
                    var stamp = context.Principal?.FindFirst("sst")?.Value;
                    if (user is null || user.IsDeactivated || string.IsNullOrEmpty(stamp)
                        || !string.Equals(stamp, await manager.GetSecurityStampAsync(user), StringComparison.Ordinal))
                        context.Fail("The account is unavailable.");
                }
            };
        });
        services.AddAuthorization();
        return services;
    }
}
