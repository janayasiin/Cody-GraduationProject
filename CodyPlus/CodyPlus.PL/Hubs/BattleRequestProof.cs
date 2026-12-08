using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using CodyPlus.BLL.Services.CodingBattle;
using CodyPlus.PL.Controllers;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Extensions.Options;

namespace CodyPlus.PL.Hubs;

internal static class BattleRequestProof
{
    private static readonly object AccountKey = new();
    internal static bool IsIssuance(HttpContext context) => string.Equals(context.Request.Path.Value?.TrimEnd('/'), "/api/coding-battle/token", StringComparison.OrdinalIgnoreCase)
        || context.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>()?.ControllerTypeInfo.AsType() == typeof(CodingBattleTokensController);
    internal static bool TryRead(HttpContext context, string scheme, out ClaimsPrincipal principal)
    {
        principal = null!;
        var headers = context.Request.Headers.Authorization;
        if (headers.Count != 1 || headers[0] is not { } header || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            || header.Length > 8192 || context.Request.Query.ContainsKey("access_token")) return false;
        try
        {
            var options = context.RequestServices.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>().Get(scheme);
            // Cryptographic proof only. Account I/O is separately scoped, bounded and timed.
            principal = new JwtSecurityTokenHandler { MapInboundClaims = false, MaximumTokenSizeInBytes = 8192 }
                .ValidateToken(header[7..].Trim(), options.TokenValidationParameters.Clone(), out _);
            return BattleIdentity.TryTicket(principal, "request-proof", out _);
        }
        catch (Exception) { return false; } // no token/exception text leaves the proof boundary
    }
    internal static void Set(HttpContext context, BattleVerifiedAccount account) => context.Items[AccountKey] = account;
    internal static BattleVerifiedAccount? Get(HttpContext context, ClaimsPrincipal? principal)
        => context.Items.TryGetValue(AccountKey, out var value) && value is BattleVerifiedAccount account && account.Matches(principal) ? account : null;
}
