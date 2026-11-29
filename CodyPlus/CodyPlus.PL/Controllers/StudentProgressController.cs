using System.IdentityModel.Tokens.Jwt;
using CodyPlus.BLL.Services.StudentProgress;
using CodyPlus.DAL.DTOs.StudentProgress;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodyPlus.PL.Controllers;

[ApiController]
[Authorize]
[Route("api/student-progress")]
public class StudentProgressController : ControllerBase
{
    private readonly IStudentProgressService _studentProgressService;

    public StudentProgressController(IStudentProgressService studentProgressService)
    {
        _studentProgressService = studentProgressService;
    }

    [HttpPost("activities/{activityId:int}/complete-lesson")]
    [ProducesResponseType<LessonCompletionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<LessonCompletionResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<LessonCompletionResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<LessonCompletionResponse>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<LessonCompletionResponse>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> CompleteLesson([FromRoute] int activityId, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var subjects = User.FindAll(JwtRegisteredClaimNames.Sub).ToList();
        if (subjects.Count != 1 || string.IsNullOrWhiteSpace(subjects[0].Value))
        {
            return Unauthorized();
        }

        var status = await _studentProgressService.CompleteLessonAsync(subjects[0].Value, activityId, cancellationToken);
        var response = new LessonCompletionResponse { Status = status.ToString() };
        if (status == LessonCompletionStatus.Completed || status == LessonCompletionStatus.AlreadyCompleted)
        {
            return Ok(response);
        }
        if (status == LessonCompletionStatus.ActivityNotFound)
        {
            return NotFound(response);
        }
        if (status == LessonCompletionStatus.NotLesson)
        {
            return BadRequest(response);
        }
        if (status is LessonCompletionStatus.Locked or LessonCompletionStatus.WatchRequirementNotMet or LessonCompletionStatus.VideoMismatch)
        {
            return Conflict(response);
        }

        if (status == LessonCompletionStatus.VideoNotConfigured)
            return StatusCode(StatusCodes.Status503ServiceUnavailable, response);

        throw new InvalidOperationException("Unexpected Lesson completion status.");
    }

    [HttpPost("activities/{activityId:int}/complete-puzzle")]
    [ProducesResponseType<PuzzleCompletionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<PuzzleCompletionResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<PuzzleCompletionResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<PuzzleCompletionResponse>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CompletePuzzle([FromRoute] int activityId, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var subjects = User.FindAll(JwtRegisteredClaimNames.Sub).ToList();
        if (subjects.Count != 1 || string.IsNullOrWhiteSpace(subjects[0].Value))
        {
            return Unauthorized();
        }

        var status = await _studentProgressService.CompletePuzzleAsync(subjects[0].Value, activityId, cancellationToken);
        var response = new PuzzleCompletionResponse { Status = status.ToString() };
        if (status == PuzzleCompletionStatus.Completed || status == PuzzleCompletionStatus.AlreadyCompleted)
        {
            return Ok(response);
        }
        if (status == PuzzleCompletionStatus.ActivityNotFound)
        {
            return NotFound(response);
        }
        if (status == PuzzleCompletionStatus.NotPuzzle)
        {
            return BadRequest(response);
        }
        if (status == PuzzleCompletionStatus.Locked)
        {
            return Conflict(response);
        }

        throw new InvalidOperationException("Unexpected Puzzle completion status.");
    }

    [HttpPost("activities/{activityId:int}/complete-game")]
    [ProducesResponseType<GameCompletionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<GameCompletionResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<GameCompletionResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<GameCompletionResponse>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CompleteGame([FromRoute] int activityId, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var subjects = User.FindAll(JwtRegisteredClaimNames.Sub).ToList();
        if (subjects.Count != 1 || string.IsNullOrWhiteSpace(subjects[0].Value))
        {
            return Unauthorized();
        }

        var status = await _studentProgressService.CompleteGameAsync(subjects[0].Value, activityId, cancellationToken);
        var response = new GameCompletionResponse { Status = status.ToString() };
        if (status == GameCompletionStatus.Completed || status == GameCompletionStatus.AlreadyCompleted)
        {
            return Ok(response);
        }
        if (status == GameCompletionStatus.ActivityNotFound)
        {
            return NotFound(response);
        }
        if (status == GameCompletionStatus.NotGame)
        {
            return BadRequest(response);
        }
        if (status == GameCompletionStatus.Locked)
        {
            return Conflict(response);
        }

        throw new InvalidOperationException("Unexpected Game completion status.");
    }

    [HttpPost("activities/{activityId:int}/complete-quiz")]
    [ProducesResponseType<QuizCompletionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<QuizCompletionResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<QuizCompletionResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<QuizCompletionResponse>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CompleteQuiz([FromRoute] int activityId, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var subjects = User.FindAll(JwtRegisteredClaimNames.Sub).ToList();
        if (subjects.Count != 1 || string.IsNullOrWhiteSpace(subjects[0].Value))
        {
            return Unauthorized();
        }

        var status = await _studentProgressService.CompleteQuizAsync(subjects[0].Value, activityId, cancellationToken);
        var response = new QuizCompletionResponse { Status = status.ToString() };
        if (status == QuizCompletionStatus.Completed || status == QuizCompletionStatus.AlreadyCompleted)
        {
            return Ok(response);
        }
        if (status == QuizCompletionStatus.ActivityNotFound)
        {
            return NotFound(response);
        }
        if (status == QuizCompletionStatus.NotQuiz)
        {
            return BadRequest(response);
        }
        if (status == QuizCompletionStatus.Locked)
        {
            return Conflict(response);
        }

        throw new InvalidOperationException("Unexpected Quiz completion status.");
    }

    [HttpGet("me")]
    [ProducesResponseType<StudentProgressResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> GetMe(CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var subjects = User.FindAll(JwtRegisteredClaimNames.Sub).ToList();
        if (subjects.Count != 1 || string.IsNullOrWhiteSpace(subjects[0].Value))
        {
            return Unauthorized();
        }

        var userId = subjects[0].Value;
        var progress = await _studentProgressService.GetProgressAsync(userId, cancellationToken);
        return Ok(progress);
    }
}
