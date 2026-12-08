using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using CodyPlus.DAL.DTOs.CodingBattle;
using Microsoft.IdentityModel.Tokens;

namespace CodyPlus.BLL.Services.CodingBattle;

public sealed class BattleTokenService(BattleTokenRegistry registry,
    BattleTokenOptions credentials, BattleOptions battle, TimeProvider clock)
{
    public (BattleTokenResponse? Token, string? Error) Issue(ClaimsPrincipal principal, BattleVerifiedAccount account)
    {
        var ids = principal.FindAll("sub").ToArray(); var stamps = principal.FindAll("sst").ToArray();
        var expirations = principal.FindAll("exp").ToArray();
        if (ids.Length != 1 || stamps.Length != 1 || expirations.Length != 1
            || !long.TryParse(expirations[0].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
            return (null, "UNAUTHORIZED");
        if (!account.Matches(principal)) return (null, "UNAUTHORIZED");
        if (!account.HasUserRole) return (null, "FORBIDDEN");
        var now = DateTimeOffset.FromUnixTimeSeconds(clock.GetUtcNow().ToUnixTimeSeconds());
        DateTimeOffset parent;
        try { parent = DateTimeOffset.FromUnixTimeSeconds(seconds); }
        catch (ArgumentOutOfRangeException) { return (null, "UNAUTHORIZED"); }
        var expires = parent < now.AddSeconds(BattleTokenOptions.LifetimeSeconds) ? parent : now.AddSeconds(BattleTokenOptions.LifetimeSeconds);
        if (expires - clock.GetUtcNow() < TimeSpan.FromSeconds(battle.RequiredTokenSeconds + battle.InitializationTimeoutSeconds))
            return (null, "TOKEN_EXPIRING");
        var id = Guid.NewGuid().ToString("N");
        if (!registry.TryIssue(id, account.UserId, expires)) return (null, "RATE_LIMITED");
        var jwt = new JwtSecurityToken(credentials.Issuer, BattleTokenOptions.Audience,
            [new("sub", account.UserId), new("sst", account.SecurityStamp), new("role", "User"), new("jti", id),
             new("token_use", BattleTokenOptions.Purpose), new("iat", now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer64)],
            now.UtcDateTime, expires.UtcDateTime, new(credentials.Key, SecurityAlgorithms.HmacSha256));
        jwt.Header["typ"] = BattleTokenOptions.TokenType;
        return (new(new JwtSecurityTokenHandler().WriteToken(jwt), expires), null);
    }
}
