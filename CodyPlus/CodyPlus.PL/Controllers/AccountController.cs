using System.IdentityModel.Tokens.Jwt;
using CodyPlus.BLL.Services.Account;
using CodyPlus.DAL.DTOs.Account;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodyPlus.PL.Controllers;

[ApiController]
[Authorize]
[Route("api/account")]
public class AccountController : ControllerBase
{
    private readonly IAccountService _accountService;

    public AccountController(IAccountService accountService)
    {
        _accountService = accountService;
    }

    [HttpGet("me")]
    [ProducesResponseType<AccountResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> GetMe(CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var userId = GetUserId();
        if (userId == null)
        {
            return Unauthorized();
        }
        var result = await _accountService.GetAsync(userId, cancellationToken);
        return ToResponse(result);
    }

    [HttpPut("me")]
    [RequestSizeLimit(16384)]
    [ProducesResponseType<AccountResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateMe([FromBody] UpdateAccountRequest request, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var userId = GetUserId();
        if (userId == null)
        {
            return Unauthorized();
        }
        var result = await _accountService.UpdateAsync(userId, request, cancellationToken);
        return ToResponse(result);
    }

    [HttpPost("change-password")]
    [RequestSizeLimit(16384)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest request,
        CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        var status = await _accountService.ChangePasswordAsync(userId, request.CurrentPassword,
            request.NewPassword, cancellationToken);
        return status switch
        {
            PasswordChangeStatus.Success => Ok(new { status = "PasswordChanged" }),
            PasswordChangeStatus.AccountNotFound => Unauthorized(),
            PasswordChangeStatus.CurrentPasswordInvalid => Problem(statusCode: StatusCodes.Status400BadRequest,
                title: "The current password is incorrect.", extensions: new Dictionary<string, object?>
                { ["code"] = "CurrentPasswordInvalid" }),
            PasswordChangeStatus.NewPasswordInvalid => Problem(statusCode: StatusCodes.Status400BadRequest,
                title: "The new password does not meet the account password requirements.", extensions: new Dictionary<string, object?>
                { ["code"] = "NewPasswordInvalid" }),
            PasswordChangeStatus.Conflict => Problem(statusCode: StatusCodes.Status409Conflict,
                title: "The account changed. Sign in again and retry."),
            _ => throw new InvalidOperationException("Unexpected password change result.")
        };
    }

    private string? GetUserId()
    {
        var subjects = User.FindAll(JwtRegisteredClaimNames.Sub).ToList();
        if (subjects.Count != 1 || string.IsNullOrWhiteSpace(subjects[0].Value))
        {
            return null;
        }
        return subjects[0].Value;
    }

    private IActionResult ToResponse(AccountResult result)
    {
        if (result.Status == AccountStatus.Success)
        {
            return Ok(result.Account);
        }
        if (result.Status == AccountStatus.AccountNotFound)
        {
            return Unauthorized();
        }
        if (result.Status == AccountStatus.Conflict)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "The account changed. Reload and try again.");
        }
        if (result.Status == AccountStatus.ValidationFailed)
        {
            ModelState.AddModelError("Account", "The profile could not be updated. Check the supplied values.");
            return ValidationProblem(ModelState);
        }
        throw new InvalidOperationException("Unexpected account result.");
    }
}
