using System.IdentityModel.Tokens.Jwt;
using CodyPlus.BLL.Services.Lessons;
using CodyPlus.DAL.DTOs.Lessons;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodyPlus.PL.Controllers;

[ApiController]
[Authorize]
[Route("api/lessons/activities/{activityId:int}/watch-progress")]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType<LessonVideoStatusResponse>(StatusCodes.Status400BadRequest)]
[ProducesResponseType<LessonVideoStatusResponse>(StatusCodes.Status404NotFound)]
[ProducesResponseType<LessonVideoStatusResponse>(StatusCodes.Status409Conflict)]
[ProducesResponseType<LessonVideoStatusResponse>(StatusCodes.Status503ServiceUnavailable)]
public sealed class LessonsController(LessonVideoProgressService lessons) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<LessonWatchProgressResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(int activityId, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var userId = GetUserId();
        return userId is null ? Unauthorized() : ToResponse(await lessons.GetAsync(userId, activityId, cancellationToken));
    }

    [HttpPost]
    [RequestSizeLimit(16384)]
    [ProducesResponseType<LessonWatchProgressResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<LessonVideoStatusResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
    public async Task<IActionResult> Save(int activityId, [FromBody] SaveLessonWatchProgressRequest request, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var userId = GetUserId();
        return userId is null ? Unauthorized() : ToResponse(await lessons.SaveAsync(userId, activityId, request, cancellationToken));
    }

    private string? GetUserId()
    {
        var subjects = User.FindAll(JwtRegisteredClaimNames.Sub).ToList();
        return subjects.Count == 1 && !string.IsNullOrWhiteSpace(subjects[0].Value) ? subjects[0].Value : null;
    }

    private IActionResult ToResponse(LessonVideoResult result)
    {
        if (result.Status == LessonVideoStatus.Success) return Ok(result.Response);
        var body = new LessonVideoStatusResponse { Status = result.Status.ToString() };
        return result.Status switch
        {
            LessonVideoStatus.InvalidRanges or LessonVideoStatus.NotLesson => BadRequest(body),
            LessonVideoStatus.ActivityNotFound => NotFound(body),
            LessonVideoStatus.VideoNotConfigured => StatusCode(StatusCodes.Status503ServiceUnavailable, body),
            _ => Conflict(body)
        };
    }
}
