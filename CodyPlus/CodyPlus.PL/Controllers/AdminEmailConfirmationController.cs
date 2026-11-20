using System.Text;
using CodyPlus.BLL.Services.Admin;
using CodyPlus.DAL.DTOs.Admin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace CodyPlus.PL.Controllers;

[ApiController]
[AllowAnonymous]
[Route("api/auth/confirm-admin-email")]
public sealed class AdminEmailConfirmationController(IAdminStudentService students) : ControllerBase
{
    [HttpGet]
    [EnableRateLimiting("email-confirmation-resend")]
    public IActionResult ConfirmationPage([FromQuery] string userId, [FromQuery] string token)
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers["Referrer-Policy"] = "no-referrer";
        Response.Headers["Content-Security-Policy"] = "default-src 'none'; style-src 'unsafe-inline'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";
        var id = System.Net.WebUtility.HtmlEncode(userId);
        var encodedToken = System.Net.WebUtility.HtmlEncode(token);
        var html = $"<!doctype html><html><body><p>Confirm this email address for CodyPlus?</p><form method=\"post\"><input type=\"hidden\" name=\"UserId\" value=\"{id}\"><input type=\"hidden\" name=\"Token\" value=\"{encodedToken}\"><button type=\"submit\">Confirm email</button></form></body></html>";
        return Content(html, "text/html; charset=utf-8");
    }

    [HttpPost]
    [EnableRateLimiting("email-confirmation-resend")]
    public async Task<IActionResult> Confirm([FromForm] AdminEmailConfirmationRequest request,
        CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        string token;
        try
        {
            token = new UTF8Encoding(false, true).GetString(
                Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlDecode(request.Token));
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException)
        {
            var response = Content("Email confirmation could not be completed.", "text/plain", Encoding.UTF8);
            response.StatusCode = StatusCodes.Status400BadRequest;
            return response;
        }

        var success = await students.ConfirmEmailChangeAsync(request.UserId, token, cancellationToken);
        var result = Content(success ? "Email address confirmed." : "Email confirmation could not be completed.",
            "text/plain", Encoding.UTF8);
        result.StatusCode = success ? StatusCodes.Status200OK : StatusCodes.Status400BadRequest;
        return result;
    }
}
