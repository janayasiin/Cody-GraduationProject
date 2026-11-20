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
    public async Task<IActionResult> Update(string id, AdminUpdateStudentRequest request, CancellationToken cancellationToken)
    {
        var result = await students.UpdateAsync(id, request, cancellationToken);
        if (result.Duplicate) return Conflict(new { status = "EmailAlreadyExists" });
        if (!result.Updated) return NotFound();
        return Ok(new { status = result.EmailPending ? "EmailVerificationRequired" : "Updated", emailPending = result.EmailPending });
    }

    [HttpDelete("{id}")]
    public async Task<IActionResult> Deactivate(string id, CancellationToken cancellationToken)
        => await students.DeactivateAsync(id, cancellationToken) ? NoContent() : NotFound();

    [HttpPost("{id}/reactivate")]
    public async Task<IActionResult> Reactivate(string id, CancellationToken cancellationToken)
        => await students.ReactivateAsync(id, cancellationToken) ? NoContent() : NotFound();
}
