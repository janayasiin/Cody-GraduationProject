using System.IdentityModel.Tokens.Jwt;
using CodyPlus.BLL.Services.Puzzles;
using CodyPlus.DAL.DTOs.Puzzles;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace CodyPlus.PL.Controllers;

// Legacy question API is intentionally not discoverable. Completion now uses StudentProgressController.
[NonController]
[ApiController]
[Authorize]
[Route("api/activities/{activityId:int}/puzzle")]
public class PuzzlesController : ControllerBase
{
    private readonly IPuzzleService _puzzleService;

    public PuzzlesController(IPuzzleService puzzleService)
    {
        _puzzleService = puzzleService;
    }

    [HttpGet]
    [ProducesResponseType<PuzzleResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Get([FromRoute] int activityId, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var userId = GetUserId();
        if (userId == null) { return Unauthorized(); }
        var result = await _puzzleService.GetAsync(userId, activityId, cancellationToken);
        return ToResponse(result);
    }

    [HttpPost("questions/{questionId:int}/submit")]
    [EnableRateLimiting("puzzle-submissions")]
    [RequestSizeLimit(16384)]
    [ProducesResponseType<PuzzleSubmissionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Submit([FromRoute] int activityId, [FromRoute] int questionId,
        [FromBody] SubmitPuzzleRequest request, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var userId = GetUserId();
        if (userId == null) { return Unauthorized(); }
        var result = await _puzzleService.SubmitAsync(userId, activityId, questionId, request, cancellationToken);
        return ToResponse(result);
    }

    private string? GetUserId()
    {
        var subjects = User.FindAll(JwtRegisteredClaimNames.Sub).ToList();
        if (subjects.Count != 1 || string.IsNullOrWhiteSpace(subjects[0].Value)) { return null; }
        return subjects[0].Value;
    }

    private IActionResult ToResponse<T>(PuzzleResult<T> result)
    {
        if (result.Status == PuzzleStatus.Success) { return Ok(result.Response); }
        var response = new { status = result.Status.ToString() };
        if (result.Status is PuzzleStatus.ActivityNotFound or PuzzleStatus.QuestionNotFound) { return NotFound(response); }
        if (result.Status is PuzzleStatus.Locked or PuzzleStatus.NotConfigured) { return Conflict(response); }
        if (result.Status is PuzzleStatus.NotPuzzle or PuzzleStatus.InvalidBlocks) { return BadRequest(response); }
        throw new InvalidOperationException("Unexpected Puzzle result.");
    }
}
