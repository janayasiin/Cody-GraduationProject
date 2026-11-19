using System.IdentityModel.Tokens.Jwt;
using CodyPlus.BLL.Services.CodingChallenges;
using CodyPlus.DAL.DTOs.CodingChallenges;
using CodyPlus.PL.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace CodyPlus.PL.Controllers;

[ApiController]
[Authorize]
[Route("api/coding-challenges/activities/{activityId:int}")]
public class CodingChallengesController : ControllerBase
{
    private readonly ICodingChallengeService _codingChallengeService;

    public CodingChallengesController(ICodingChallengeService codingChallengeService)
    {
        _codingChallengeService = codingChallengeService;
    }

    [HttpGet]
    [ProducesResponseType<CodingChallengeResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<CodingChallengeStatusResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<CodingChallengeStatusResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<CodingChallengeStatusResponse>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Get([FromRoute] int activityId, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var userId = GetUserId();
        if (userId == null)
        {
            return Unauthorized();
        }
        var result = await _codingChallengeService.GetAsync(userId, activityId, cancellationToken);
        return ToResponse(result.Status, result.Response);
    }

    [HttpPost("run")]
    [EnableRateLimiting(CodingChallengeRateLimitExtensions.RunPolicy)]
    [RequestSizeLimit(131072)]
    [ProducesResponseType<CodeRunResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<CodingChallengeStatusResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<CodingChallengeStatusResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<CodingChallengeStatusResponse>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<CodingChallengeStatusResponse>(StatusCodes.Status503ServiceUnavailable)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Run([FromRoute] int activityId, [FromBody] RunCodeRequest request,
        CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var userId = GetUserId();
        if (userId == null)
        {
            return Unauthorized();
        }
        var result = await _codingChallengeService.RunAsync(userId, activityId, request, cancellationToken);
        return ToResponse(result.Status, result.Response);
    }

    [HttpPost("evaluate")]
    [EnableRateLimiting(CodingChallengeRateLimitExtensions.EvaluatePolicy)]
    [RequestSizeLimit(131072)]
    [ProducesResponseType<CodingChallengeEvaluationResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<CodingChallengeEvaluationResponse>(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType<CodingChallengeStatusResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<CodingChallengeStatusResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<CodingChallengeStatusResponse>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<CodingChallengeStatusResponse>(StatusCodes.Status503ServiceUnavailable)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Evaluate([FromRoute] int activityId,
        [FromBody] EvaluateCodingChallengeRequest request, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var userId = GetUserId();
        if (userId == null)
        {
            return Unauthorized();
        }
        var result = await _codingChallengeService.EvaluateAsync(userId, activityId, request, cancellationToken);
        return ToResponse(result.Status, result.Response);
    }

    [HttpPost("hint")]
    [EnableRateLimiting(CodingChallengeRateLimitExtensions.HintPolicy)]
    [RequestSizeLimit(131072)]
    [ProducesResponseType<CodingChallengeHintResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<CodingChallengeStatusResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<CodingChallengeStatusResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<CodingChallengeStatusResponse>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<CodingChallengeStatusResponse>(StatusCodes.Status503ServiceUnavailable)]
    [ProducesResponseType<CodingChallengeHintStatusResponse>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<CodingChallengeHintStatusResponse>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<CodingChallengeHintStatusResponse>(StatusCodes.Status503ServiceUnavailable)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Hint([FromRoute] int activityId, [FromBody] CodingChallengeHintRequest request,
        CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var userId = GetUserId();
        if (userId == null)
        {
            return Unauthorized();
        }
        var result = await _codingChallengeService.GetHintAsync(userId, activityId, request, cancellationToken);
        if (result.Status is CodingChallengeActionStatus.HintLimitReached
            or CodingChallengeActionStatus.HintGenerationInProgress
            or CodingChallengeActionStatus.HintReservationUnavailable)
        {
            var status = new CodingChallengeHintStatusResponse
            {
                Status = result.Status.ToString(),
                HintsUsed = result.HintsUsed ?? 0,
                HintsRemaining = result.HintsRemaining ?? 3
            };
            if (result.Status == CodingChallengeActionStatus.HintLimitReached)
            {
                return StatusCode(StatusCodes.Status429TooManyRequests, status);
            }
            if (result.Status == CodingChallengeActionStatus.HintReservationUnavailable)
            {
                Response.Headers["Retry-After"] = "5";
                return StatusCode(StatusCodes.Status503ServiceUnavailable, status);
            }
            return Conflict(status);
        }
        return ToResponse(result.Status, result.Response);
    }

    [HttpGet("hints")]
    [ProducesResponseType<CodingChallengeHintHistoryResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<CodingChallengeStatusResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<CodingChallengeStatusResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<CodingChallengeStatusResponse>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> GetHintHistory([FromRoute] int activityId,
        CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var userId = GetUserId();
        if (userId == null)
        {
            return Unauthorized();
        }
        var result = await _codingChallengeService.GetHintHistoryAsync(userId, activityId, cancellationToken);
        return ToResponse(result.Status, result.Response);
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

    private IActionResult ToResponse<T>(CodingChallengeActionStatus status, T? response)
    {
        if (status == CodingChallengeActionStatus.StructuralInconclusive)
        {
            return UnprocessableEntity(response);
        }
        if (response != null && status is CodingChallengeActionStatus.Success
            or CodingChallengeActionStatus.CompilationError or CodingChallengeActionStatus.RuntimeError
            or CodingChallengeActionStatus.TimeLimitExceeded or CodingChallengeActionStatus.Rejected
            or CodingChallengeActionStatus.Completed or CodingChallengeActionStatus.AlreadyCompleted)
        {
            return Ok(response);
        }
        var error = new CodingChallengeStatusResponse { Status = status.ToString() };
        if (status == CodingChallengeActionStatus.ActivityNotFound)
        {
            return NotFound(error);
        }
        if (status is CodingChallengeActionStatus.NotCodingChallenge or CodingChallengeActionStatus.InvalidRequest)
        {
            return BadRequest(error);
        }
        if (status is CodingChallengeActionStatus.Locked or CodingChallengeActionStatus.NotConfigured)
        {
            return Conflict(error);
        }
        if (status == CodingChallengeActionStatus.ProviderUnavailable)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, error);
        }
        if (status == CodingChallengeActionStatus.HintGenerationInProgress)
        {
            return Conflict(error);
        }
        if (status == CodingChallengeActionStatus.HintLimitReached)
        {
            return StatusCode(StatusCodes.Status429TooManyRequests, error);
        }
        throw new InvalidOperationException("Unexpected Coding Challenge response status.");
    }
}
