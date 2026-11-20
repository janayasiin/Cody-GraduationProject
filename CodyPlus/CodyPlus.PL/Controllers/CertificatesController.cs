using System.IdentityModel.Tokens.Jwt;
using CodyPlus.BLL.Services.Certificates;
using CodyPlus.DAL.DTOs.Certificates;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodyPlus.PL.Controllers;

[ApiController]
[Authorize]
[Route("api/certificates")]
public sealed class CertificatesController(ICertificateService certificates) : ControllerBase
{
    [HttpGet("me")]
    [ProducesResponseType<CertificateResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(void), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")]
    public async Task<IActionResult> GetMe(CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var subjects = User.FindAll(JwtRegisteredClaimNames.Sub).ToList();
        if (subjects.Count != 1 || string.IsNullOrWhiteSpace(subjects[0].Value)) return Unauthorized();
        var response = await certificates.GetAsync(subjects[0].Value, cancellationToken);
        return response is null ? Unauthorized() : Ok(response);
    }
}
