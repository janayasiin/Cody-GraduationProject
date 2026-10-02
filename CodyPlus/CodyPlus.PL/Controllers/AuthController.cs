using CodyPlus.BLL.Services.Authentication;
using CodyPlus.DAL.DTOs.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using CodyPlus.PL.Pages;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Antiforgery;
using CodyPlus.PL.Filters;

namespace CodyPlus.PL.Controllers;

[ApiController]
[AllowAnonymous]
[Route("api/auth")]
public class AuthController : ControllerBase
{
    private readonly IAuthenticationService _authenticationService;
    private readonly ILogger<AuthController> _logger;

    public AuthController(IAuthenticationService authenticationService, ILogger<AuthController> logger)
    {
        _authenticationService = authenticationService;
        _logger = logger;
    }

    [HttpPost("register")]
    [ProducesResponseType<RegisterResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<RegisterResponse>> Register(RegisterRequest request)
    {
        try
        {
            var result = await _authenticationService.RegisterAsync(request);
            if (result.User is null)
            {
                foreach (var error in result.Errors)
                {
                    ModelState.AddModelError("Registration", error);
                }

                return ValidationProblem(modelStateDictionary: ModelState, extensions: new Dictionary<string, object?>
                { ["code"] = AuthenticationCodes.ValidationFailed, ["errorCodes"] = result.ErrorCodes });
            }

            return StatusCode(StatusCodes.Status201Created, result.User);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "User registration failed.");
            return Problem(statusCode: StatusCodes.Status500InternalServerError,
                title: "Registration could not be completed. Please try again later.",
                extensions: new Dictionary<string, object?> { ["code"] = AuthenticationCodes.OperationFailed });
        }
    }

    [HttpGet("csrf")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IActionResult GetCsrfToken([FromServices] IAntiforgery antiforgery)
    {
        Response.Headers.CacheControl = "no-store";
        var tokens = antiforgery.GetAndStoreTokens(HttpContext);
        return Ok(new { requestToken = tokens.RequestToken });
    }

    [HttpPost("login")]
    [ServiceFilter(typeof(CsrfValidationFilter))]
    [ProducesResponseType<LoginResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    // The header parameter exposes the required header in OpenAPI; the antiforgery filter validates it.
    public async Task<ActionResult<LoginResponse>> Login(LoginRequest request,
        [FromHeader(Name = "X-CSRF-TOKEN")] string? csrfToken = null)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            var result = await _authenticationService.LoginAsync(request);
            var session = result.Session;
            if (session is null)
                return Problem(statusCode: 401, title: result.Error ?? "Invalid email or password.",
                    extensions: new Dictionary<string, object?> { ["code"] = result.Code ?? AuthenticationCodes.InvalidCredentials });

            SetRefreshCookie(session);
            return Ok(session.Response);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Login failed.");
            return Problem(statusCode: 500, title: "Login could not be completed. Please try again later.",
                extensions: new Dictionary<string, object?> { ["code"] = AuthenticationCodes.OperationFailed });
        }
    }

    [HttpGet("confirm-email")]
    [Produces("text/html")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ConfirmEmail([FromQuery] string? userId, [FromQuery] string? token)
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers["Referrer-Policy"] = "no-referrer";
        Response.Headers["Content-Security-Policy"] = "default-src 'none'; style-src 'unsafe-inline'; frame-ancestors 'none'; base-uri 'none'";
        var succeeded = false;
        try
        {
            succeeded = await _authenticationService.ConfirmEmailAsync(userId, token);
        }
        catch (Exception)
        {
            _logger.LogError("Email confirmation could not be completed.");
        }

        return new ContentResult
        {
            Content = EmailConfirmationPage.Render(succeeded),
            ContentType = "text/html; charset=utf-8",
            StatusCode = succeeded ? StatusCodes.Status200OK : StatusCodes.Status400BadRequest
        };
    }

    [HttpPost("refresh")]
    [ServiceFilter(typeof(CsrfValidationFilter))]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<RefreshTokenResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<RefreshTokenResponse>> Refresh(
        [FromHeader(Name = "X-CSRF-TOKEN")] string? csrfToken = null)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            var rawToken = Request.Cookies[RefreshCookieName];
            var session = string.IsNullOrWhiteSpace(rawToken) ? null : await _authenticationService.RefreshAsync(rawToken);
            if (session is null)
                return Problem(statusCode: 401, title: "Invalid or expired session. Please log in again.",
                    extensions: new Dictionary<string, object?> { ["code"] = AuthenticationCodes.InvalidSession });

            SetRefreshCookie(session);
            return Ok(new RefreshTokenResponse
            {
                AccessToken = session.Response.AccessToken,
                ExpiresAt = session.Response.ExpiresAt,
                User = session.Response.User
            });
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Session refresh failed.");
            return Problem(statusCode: 500, title: "Session refresh could not be completed. Please try again later.",
                extensions: new Dictionary<string, object?> { ["code"] = AuthenticationCodes.OperationFailed });
        }
    }

    [HttpPost("logout")]
    [ServiceFilter(typeof(CsrfValidationFilter))]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout(
        [FromHeader(Name = "X-CSRF-TOKEN")] string? csrfToken = null)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            await _authenticationService.LogoutAsync(Request.Cookies[RefreshCookieName]);
            Response.Cookies.Delete(RefreshCookieName, RefreshCookieOptions());
            return NoContent();
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Logout failed.");
            return Problem(statusCode: 500, title: "Logout could not be completed. Please try again later.",
                extensions: new Dictionary<string, object?> { ["code"] = AuthenticationCodes.OperationFailed });
        }
    }

    [HttpPost("forgot-password")]
    [HttpPost("resend-password-reset-code")]
    [EnableRateLimiting("password-reset")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> SendPasswordResetCode(ForgotPasswordRequest request)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            await _authenticationService.SendPasswordResetCodeAsync(request.Email);
        }
        catch (Exception)
        {
            // Identical public result for unknown/ineligible users, cooldowns, and delivery failures.
            _logger.LogWarning("Password reset code request could not be completed.");
        }
        return Ok(new { code = AuthenticationCodes.PasswordResetRequested, message = "If your account is eligible, a password reset code will be sent. Please check your email." });
    }

    [HttpPost("verify-password-reset-code")]
    [EnableRateLimiting("password-reset")]
    [ProducesResponseType<VerifyPasswordResetCodeResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> VerifyPasswordResetCode(VerifyPasswordResetCodeRequest request)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            var result = await _authenticationService.VerifyPasswordResetCodeAsync(request);
            return result is null
                ? Problem(statusCode: 400, title: "Invalid or expired verification code.",
                    extensions: new Dictionary<string, object?> { ["code"] = AuthenticationCodes.InvalidResetCode })
                : Ok(result);
        }
        catch (Exception)
        {
            _logger.LogWarning("Password reset code verification could not be completed.");
            return Problem(statusCode: 500, title: "Verification could not be completed. Please try again later.",
                extensions: new Dictionary<string, object?> { ["code"] = AuthenticationCodes.OperationFailed });
        }
    }

    [HttpPost("reset-password")]
    [EnableRateLimiting("password-reset")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> ResetPassword(ResetPasswordRequest request)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            var result = await _authenticationService.ResetPasswordAsync(request);
            if (!result.Succeeded)
            {
                foreach (var error in result.Errors)
                    ModelState.AddModelError("PasswordReset", error);
                return ValidationProblem(modelStateDictionary: ModelState, extensions: new Dictionary<string, object?>
                { ["code"] = AuthenticationCodes.ValidationFailed, ["errorCodes"] = result.ErrorCodes });
            }
            return Ok(new { code = AuthenticationCodes.PasswordResetCompleted, message = "Your password has been reset. You can now sign in." });
        }
        catch (Exception)
        {
            _logger.LogWarning("Password reset could not be completed.");
            return Problem(statusCode: 500, title: "Password reset could not be completed. Please try again later.",
                extensions: new Dictionary<string, object?> { ["code"] = AuthenticationCodes.OperationFailed });
        }
    }

    private const string RefreshCookieName = "codyplus_refresh_token";

    private static CookieOptions RefreshCookieOptions(DateTimeOffset? expires = null) => new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.None,
        Path = "/api/auth",
        Expires = expires,
        IsEssential = true
    };

    private void SetRefreshCookie(AuthenticationSession session) =>
        Response.Cookies.Append(RefreshCookieName, session.RawRefreshToken, RefreshCookieOptions(session.RefreshTokenExpiresAt));
}
