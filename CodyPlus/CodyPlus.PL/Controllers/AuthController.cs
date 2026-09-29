using CodyPlus.BLL.Services.Authentication;
using CodyPlus.DAL.DTOs.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;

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

                return ValidationProblem(ModelState);
            }

            return StatusCode(StatusCodes.Status201Created, result.User);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "User registration failed.");
            return Problem(statusCode: StatusCodes.Status500InternalServerError,
                title: "Registration could not be completed. Please try again later.");
        }
    }

    [HttpPost("login")]
    [ProducesResponseType<LoginResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<LoginResponse>> Login(LoginRequest request)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            var session = await _authenticationService.LoginAsync(request);
            if (session is null)
                return Problem(statusCode: 401, title: "Invalid email or password.");

            SetRefreshCookie(session);
            return Ok(session.Response);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Login failed.");
            return Problem(statusCode: 500, title: "Login could not be completed. Please try again later.");
        }
    }

    [HttpPost("refresh")]
    [ProducesResponseType<RefreshTokenResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<RefreshTokenResponse>> Refresh()
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            var rawToken = Request.Cookies[RefreshCookieName];
            var session = string.IsNullOrWhiteSpace(rawToken) ? null : await _authenticationService.RefreshAsync(rawToken);
            if (session is null)
                return Problem(statusCode: 401, title: "Invalid or expired session. Please log in again.");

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
            return Problem(statusCode: 500, title: "Session refresh could not be completed. Please try again later.");
        }
    }

    [HttpPost("logout")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout()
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
            return Problem(statusCode: 500, title: "Logout could not be completed. Please try again later.");
        }
    }

    private const string RefreshCookieName = "codyplus_refresh_token";

    private static CookieOptions RefreshCookieOptions(DateTimeOffset? expires = null) => new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Strict,
        Path = "/api/auth",
        Expires = expires,
        IsEssential = true
    };

    private void SetRefreshCookie(AuthenticationSession session) =>
        Response.Cookies.Append(RefreshCookieName, session.RawRefreshToken, RefreshCookieOptions(session.RefreshTokenExpiresAt));
}
