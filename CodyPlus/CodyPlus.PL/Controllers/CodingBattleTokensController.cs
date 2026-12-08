using CodyPlus.BLL.Services.CodingBattle;
using CodyPlus.DAL.DTOs.CodingBattle;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using CodyPlus.PL.Hubs;

namespace CodyPlus.PL.Controllers;

[ApiController]
[Route("api/coding-battle")]
[Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme, Roles = "User")]
public sealed class CodingBattleTokensController(BattleOptions options, IServiceProvider services) : ControllerBase
{
    [HttpPost("token")]
    [ProducesResponseType<BattleTokenResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(void), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(void), StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public IActionResult Issue()
    {
        Response.Headers.CacheControl = "no-store";
        if (!options.Enabled) return Failure(503, "BATTLE_UNAVAILABLE");
        // Disabled deployments do not construct the signer or require a Battle signing secret.
        var account = BattleRequestProof.Get(HttpContext, User);
        if (account is null) return Unauthorized();
        var result = services.GetRequiredService<BattleTokenService>().Issue(User, account);
        return result.Token is not null ? Ok(result.Token) : result.Error switch
        {
            "UNAUTHORIZED" => Unauthorized(), "FORBIDDEN" => Forbid(JwtBearerDefaults.AuthenticationScheme),
            "TOKEN_EXPIRING" => Failure(409, "TOKEN_EXPIRING"), _ => Failure(429, "RATE_LIMITED")
        };
    }
    private ObjectResult Failure(int status, string code) => Problem(statusCode: status,
        title: "The Battle credential could not be issued.", extensions: new Dictionary<string, object?> { ["code"] = code });
}
