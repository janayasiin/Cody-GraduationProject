 using CodyPlus.BLL.Services.Admin;
using CodyPlus.DAL.DTOs.Admin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace CodyPlus.PL.Controllers;

[ApiController]
[Authorize(Roles = "Admin")]
[Route("api/admin/students")]
public sealed class AdminStudentsController(IAdminStudentService students) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<AdminStudentListResponse>> List([FromQuery] AdminStudentPageRequest request, CancellationToken cancellationToken)
        => Ok(await students.ListAsync(request, cancellationToken));

    [HttpGet("{id}")]
    public async Task<ActionResult<AdminStudentDetailsResponse>> Get(string id, CancellationToken cancellationToken)
    {
        var student = await students.GetAsync(id, cancellationToken);
        return student is null ? NotFound() : Ok(student);
    }

    [HttpPost]
    [RequestSizeLimit(16384)]
    [ProducesResponseType<AdminCreateStudentResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<AdminStudentStatusResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(void), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(void), StatusCodes.Status403Forbidden)]
    [ProducesResponseType<AdminStudentStatusResponse>(StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(void), StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status415UnsupportedMediaType, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")]
    public async Task<IActionResult> Create(AdminCreateStudentRequest request, CancellationToken cancellationToken)
    {
        var result = await students.CreateAsync(request, cancellationToken);
        if (result.Duplicate) return Conflict(new { status = "EmailAlreadyExists" });
        if (result.PasswordPolicyFailed) return BadRequest(new { status = "PasswordPolicyFailed" });
        return result.Created ? StatusCode(StatusCodes.Status201Created, new
        { studentId = result.StudentId, status = result.ActivationEmailSent ? "ActivationEmailSent" : "ActivationEmailUnavailable" }) : BadRequest(new { status = "StudentCreationFailed" });
    }

    [HttpPost("{id}/resend-activation")]
    [EnableRateLimiting("email-confirmation-resend")]
    [ProducesResponseType<AdminStudentStatusResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(void), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(void), StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<AdminStudentStatusResponse>(StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(void), StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")]
    public async Task<IActionResult> ResendActivation(string id, CancellationToken cancellationToken)
    {
        var result = await students.ResendActivationAsync(id, cancellationToken);
        return result switch
        {
            AdminActivationStatus.NotFound => NotFound(),
            AdminActivationStatus.AlreadyConfirmed => Conflict(new { status = "AlreadyConfirmed" }),
            _ => Accepted(new { status = result == AdminActivationStatus.Sent ? "ActivationEmailSent" : "ActivationEmailUnavailable" })
        };
    }

    [HttpPut("{id}")]
    [ProducesResponseType<AdminUpdateStudentResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType(typeof(void), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(void), StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<AdminStudentStatusResponse>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status415UnsupportedMediaType, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")]
    public async Task<IActionResult> Update(string id, AdminUpdateStudentRequest request, CancellationToken cancellationToken)
    {
        var result = await students.UpdateAsync(id, request, cancellationToken);
        if (result.Duplicate) return Conflict(new { status = "EmailAlreadyExists" });
        if (!result.Updated) return NotFound();
        return Ok(new { status = result.EmailPending ? "EmailVerificationRequired" : "Updated", emailPending = result.EmailPending });
    }

    [HttpDelete("{id}")]
    [ProducesResponseType(typeof(void), StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(void), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(void), StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")]
    public async Task<IActionResult> Deactivate(string id, CancellationToken cancellationToken)
        => await students.DeactivateAsync(id, cancellationToken) ? NoContent() : NotFound();

    [HttpPost("{id}/reactivate")]
    [ProducesResponseType(typeof(void), StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(void), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(void), StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")]
    public async Task<IActionResult> Reactivate(string id, CancellationToken cancellationToken)
        => await students.ReactivateAsync(id, cancellationToken) ? NoContent() : NotFound();
}
