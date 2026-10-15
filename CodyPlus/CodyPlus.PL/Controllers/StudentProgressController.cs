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
        if (status == LessonCompletionStatus.Locked)
        {
            return Conflict(response);
        }

        throw new InvalidOperationException("Unexpected Lesson completion status.");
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
