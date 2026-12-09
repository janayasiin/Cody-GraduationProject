using CodyPlus.BLL.Services.CodingBattle;
using CodyPlus.DAL.Models;
using CodyPlus.PL.Hubs;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.IdentityModel.Tokens;
using System.Security.Cryptography;

namespace CodyPlus.PL.Extensions;

internal static class BattleJwtExtensions
{
    internal static void AddBattleJwt(this IServiceCollection services, IConfiguration configuration)
    {
        byte[] key, applicationKey;
        try
        {
            key = Convert.FromBase64String(configuration["CodingBattle:Authentication:SigningKey"] ?? "");
            applicationKey = Convert.FromBase64String(configuration["Jwt:Key"] ?? "");
        }
        catch (FormatException) { throw new InvalidOperationException("A separate valid Battle signing key is required."); }
        var issuer = configuration["Jwt:Issuer"];
        if (key.Length < 32 || CryptographicOperations.FixedTimeEquals(key, applicationKey)
            || string.IsNullOrWhiteSpace(issuer) || configuration["Jwt:Audience"] == BattleTokenOptions.Audience)
            throw new InvalidOperationException("A separate valid Battle signing key and credential domain are required.");
        var settings = new BattleTokenOptions { Issuer = issuer, Key = new(key) };
        services.AddSingleton(settings);
        services.AddSingleton<BattleTokenRegistry>();
        services.AddScoped<BattleTokenService>();
        // Do not change any default scheme or widen the existing REST token validation.
        services.AddAuthentication().AddJwtBearer(BattleTokenOptions.Scheme, _ => { });
        services.AddOptions<JwtBearerOptions>(BattleTokenOptions.Scheme).Configure<TimeProvider>((jwt, clock) =>
        {
            jwt.MapInboundClaims = false; jwt.IncludeErrorDetails = false;
            jwt.TokenValidationParameters = new()
            {
                ValidateIssuer = true, ValidIssuer = settings.Issuer,
                ValidateAudience = true, ValidAudience = BattleTokenOptions.Audience,
                ValidateIssuerSigningKey = true, IssuerSigningKey = settings.Key,
                ValidateLifetime = true, RequireExpirationTime = true, RequireSignedTokens = true,
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256], ValidTypes = [BattleTokenOptions.TokenType],
                ClockSkew = TimeSpan.Zero, NameClaimType = "sub", RoleClaimType = "role",
                LifetimeValidator = (notBefore, expires, _, _) =>
                {
                    var now = clock.GetUtcNow().UtcDateTime;
                    return expires.HasValue && expires > now && (!notBefore.HasValue || notBefore <= now);
                }
            };
            jwt.Events = new()
            {
                OnMessageReceived = context =>
                {
                    if (!BattleIdentity.IsPath(context.Request.Path) || context.Request.Query.ContainsKey("access_token")) context.NoResult();
                    return Task.CompletedTask;
                },
                OnTokenValidated = context =>
                {
                    var principal = context.Principal;
                    var ids = principal?.FindAll("jti").ToArray() ?? [];
                    var purposes = principal?.FindAll("token_use").ToArray() ?? [];
                    if (!BattleIdentity.TryTicket(principal, "validated-transport", out var ticket)
                        || ids.Length != 1 || !Guid.TryParseExact(ids[0].Value, "N", out _)
                        || purposes.Length != 1 || purposes[0].Value != BattleTokenOptions.Purpose
                        || !context.HttpContext.RequestServices.GetRequiredService<BattleTokenRegistry>()
                            .IsKnown(ids[0].Value, ticket.UserId, ticket.ExpiresAt))
                    { context.Fail("The Battle credential is unavailable."); return Task.CompletedTask; }
                    if (BattleRequestProof.Get(context.HttpContext, principal) is not { HasUserRole: true })
                    {
                        context.Fail("The Battle account is unavailable."); return Task.CompletedTask;
                    }
                    context.Properties.ExpiresUtc = ticket.ExpiresAt;
                    return Task.CompletedTask;
                }
            };
        });
    }
}
