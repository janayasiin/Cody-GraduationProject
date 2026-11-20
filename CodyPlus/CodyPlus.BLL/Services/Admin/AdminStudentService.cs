using System.Text;
using CodyPlus.BLL.Services.Authentication;
using CodyPlus.BLL.Services.Email;
using CodyPlus.BLL.Services.Email.Templates;
using CodyPlus.BLL.Services.StudentProgress;
using CodyPlus.DAL.Data;
using CodyPlus.DAL.DTOs.Admin;
using CodyPlus.DAL.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CodyPlus.BLL.Services.Admin;

public sealed class AdminStudentService(
    UserManager<ApplicationUser> users,
    ApplicationDbContext db,
    StudentProgressService progress,
    IEmailSender email,
    IOptions<EmailConfirmationOptions> confirmation,
    ILogger<AdminStudentService> logger) : IAdminStudentService
{
    private const string UserRole = "User";
    private static readonly TimeSpan PendingEmailLifetime = TimeSpan.FromHours(24);

    private IQueryable<ApplicationUser> Students() => AdminStudentQueries.Students(db);

    public async Task<AdminStudentListResponse> ListAsync(AdminStudentPageRequest request, CancellationToken cancellationToken)
    {
        var query = Students();
        if (!request.IncludeDeactivated) query = query.Where(user => !user.IsDeactivated);
        var search = request.Search?.Trim();
        if (!string.IsNullOrEmpty(search))
            query = query.Where(user => user.FullName.Contains(search) || (user.Email != null && user.Email.Contains(search)));
        var total = await query.CountAsync(cancellationToken);
        var pageUsers = await query.OrderBy(user => user.FullName).ThenBy(user => user.Id)
            .Skip((request.Page - 1) * request.PageSize).Take(request.PageSize)
            .Select(user => new { user.Id, user.FullName, user.Email, user.CreatedAt, user.IsDeactivated })
            .ToListAsync(cancellationToken);
        var ids = pageUsers.Select(user => user.Id).ToArray();
        var stageRows = await (from p in db.UserActivityProgresses
                               join a in db.Activities on p.ActivityId equals a.Id
                               join s in db.Stages on a.StageId equals s.Id
                               where ids.Contains(p.UserId)
                               group new { p, a, s } by new { p.UserId, s.Order } into g
                               select new
                               {
                                   g.Key.UserId,
                                   StageOrder = g.Key.Order,
                                   Count = g.Count(),
                                   Xp = g.Sum(x => x.a.XpReward)
                               }).ToListAsync(cancellationToken);
        var stageCatalog = await db.Stages.OrderBy(stage => stage.Order)
            .Select(stage => new { stage.Order, ActivityCount = stage.Activities.Count })
            .ToListAsync(cancellationToken);
        var aggregates = pageUsers.ToDictionary(user => user.Id, user =>
        {
            var completedByStage = stageRows.Where(row => row.UserId == user.Id)
                .ToDictionary(row => row.StageOrder, row => row);
            var currentStage = stageCatalog.FirstOrDefault(stage =>
                (completedByStage.GetValueOrDefault(stage.Order)?.Count ?? 0) < stage.ActivityCount)?.Order
                ?? stageCatalog.LastOrDefault()?.Order ?? 1;
            return new
            {
                CurrentStage = currentStage,
                Count = completedByStage.Values.Sum(row => row.Count),
                Xp = completedByStage.Values.Sum(row => row.Xp)
            };
        });
        return new AdminStudentListResponse
        {
            Page = request.Page, PageSize = request.PageSize, TotalCount = total,
            Students = pageUsers.Select(user => ToResponse(user.Id, user.FullName, user.Email, user.CreatedAt,
                user.IsDeactivated, aggregates[user.Id].CurrentStage,
                aggregates[user.Id].Xp, aggregates[user.Id].Count)).ToArray()
        };
    }

    public async Task<AdminStudentDetailsResponse?> GetAsync(string id, CancellationToken cancellationToken)
    {
        var user = await Students().Where(item => item.Id == id)
            .Select(item => new { item.Id, item.FullName, item.Email, item.CreatedAt, item.IsDeactivated }).SingleOrDefaultAsync(cancellationToken);
        if (user is null) return null;
        var result = ToResponse(user.Id, user.FullName, user.Email, user.CreatedAt, user.IsDeactivated, null, 0, 0);
        var summary = await progress.GetProgressAsync(id, cancellationToken);
        var completedStages = summary.Stages.Count(stage => stage.Activities.Count > 0
            && stage.CompletedActivitiesCount == stage.Activities.Count);
        return new AdminStudentDetailsResponse
        {
            Id = result.Id, FullName = result.FullName, Email = result.Email, CreatedAt = result.CreatedAt,
            AccountStatus = result.AccountStatus, CurrentStage = summary.Stages.FirstOrDefault(stage =>
                stage.IsUnlocked && stage.CompletedActivitiesCount < stage.Activities.Count)?.Order
                ?? summary.Stages.LastOrDefault()?.Order ?? summary.Stages.FirstOrDefault()?.Order ?? 1,
            TotalXp = summary.TotalXp, CompletedActivitiesCount = summary.CompletedActivitiesCount,
            CompletedStagesCount = completedStages,
            Stages = summary.Stages.Select(stage => new AdminStudentStageResponse
            {
                StageId = stage.StageId, Order = stage.Order, CompletedActivitiesCount = stage.CompletedActivitiesCount,
                ProgressPercentage = stage.ProgressPercentage, IsUnlocked = stage.IsUnlocked
            }).ToArray()
        };
    }

    public async Task<(bool Created, bool Duplicate, bool ActivationEmailSent, string? StudentId, bool PasswordPolicyFailed)> CreateAsync(AdminCreateStudentRequest request, CancellationToken cancellationToken)
    {
        var emailAddress = request.Email.Trim();
        if (await users.FindByEmailAsync(emailAddress) is not null) return (false, true, false, null, false);
        var user = new ApplicationUser
        {
            UserName = emailAddress, Email = emailAddress, FullName = request.FullName.Trim(),
            EmailConfirmed = false, CreatedAt = DateTimeOffset.UtcNow
        };
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var created = await users.CreateAsync(user, request.TemporaryPassword);
        if (!created.Succeeded)
            return (false, created.Errors.Any(error => error.Code is "DuplicateEmail" or "DuplicateUserName"), false,
                null, created.Errors.Any(error => error.Code.StartsWith("Password", StringComparison.Ordinal)));
        var role = await users.AddToRoleAsync(user, UserRole);
        if (!role.Succeeded) throw new InvalidOperationException("Admin-created student role assignment failed.");
        await transaction.CommitAsync(cancellationToken);
        // Account remains unconfirmed if delivery fails; the Admin can safely resend activation.
        var sent = await SendActivationAsync(user, cancellationToken);
        return (true, false, sent, user.Id, false);
    }

    public async Task<(bool Updated, bool Duplicate, bool EmailPending)> UpdateAsync(string id, AdminUpdateStudentRequest request, CancellationToken cancellationToken)
    {
        var user = await Students().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (user is null) return (false, false, false);
        var newEmail = request.Email.Trim();
        if (!string.Equals(user.Email, newEmail, StringComparison.OrdinalIgnoreCase))
        {
            var other = await users.FindByEmailAsync(newEmail);
            if (other is not null && other.Id != user.Id) return (false, true, false);
            var now = DateTimeOffset.UtcNow;
            var pendingExpiry = await Students().Where(item => item.Id != id && item.PendingEmail == newEmail)
                .Select(item => item.PendingEmailExpiresAt).FirstOrDefaultAsync(cancellationToken);
            if (pendingExpiry.HasValue && pendingExpiry.Value > now) return (false, true, false);
            user.FullName = request.FullName.Trim();
            user.PendingEmail = newEmail;
            user.PendingEmailExpiresAt = DateTimeOffset.UtcNow.Add(PendingEmailLifetime);
            var update = await users.UpdateAsync(user);
            if (!update.Succeeded) return (false, update.Errors.Any(e => e.Code.Contains("Duplicate", StringComparison.Ordinal)), false);
            await SendEmailChangeAsync(user, newEmail, cancellationToken);
            return (true, false, true);
        }
        user.FullName = request.FullName.Trim();
        user.PendingEmail = null;
        user.PendingEmailExpiresAt = null;
        var result = await users.UpdateAsync(user);
        return (result.Succeeded, result.Errors.Any(e => e.Code.Contains("Duplicate", StringComparison.Ordinal)), false);
    }

    public async Task<bool> ConfirmEmailChangeAsync(string id, string token, CancellationToken cancellationToken)
    {
        var user = await Students().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (user?.PendingEmail is null || user.PendingEmailExpiresAt is not { } expiresAt
            || expiresAt <= DateTimeOffset.UtcNow) return false;
        var emailAddress = user.PendingEmail;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var result = await users.ChangeEmailAsync(user, emailAddress, token);
        if (!result.Succeeded) return false;
        user.UserName = emailAddress;
        user.PendingEmail = null;
        user.PendingEmailExpiresAt = null;
        var update = await users.UpdateAsync(user);
        if (!update.Succeeded) return false;
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<AdminActivationStatus> ResendActivationAsync(string id, CancellationToken cancellationToken)
    {
        var user = await Students().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (user is null) return AdminActivationStatus.NotFound;
        if (user.EmailConfirmed) return AdminActivationStatus.AlreadyConfirmed;
        if (!await users.HasPasswordAsync(user)) return AdminActivationStatus.DeliveryFailed;
        return await SendActivationAsync(user, cancellationToken)
            ? AdminActivationStatus.Sent : AdminActivationStatus.DeliveryFailed;
    }

    public async Task<bool> DeactivateAsync(string id, CancellationToken cancellationToken)
    {
        var user = await Students().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (user is null) return false;
        if (user.IsDeactivated) return true;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        user.IsDeactivated = true;
        var stamp = await users.UpdateSecurityStampAsync(user);
        if (!stamp.Succeeded) return false;
        var now = DateTimeOffset.UtcNow;
        var updated = await users.UpdateAsync(user);
        if (!updated.Succeeded) return false;
        await db.RefreshTokens.Where(token => token.UserId == id && token.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(token => token.RevokedAt, (DateTimeOffset?)now), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<bool> ReactivateAsync(string id, CancellationToken cancellationToken)
    {
        var user = await Students().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (user is null) return false;
        if (!user.IsDeactivated) return true;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        user.IsDeactivated = false;
        var stamp = await users.UpdateSecurityStampAsync(user);
        if (!stamp.Succeeded) return false;
        var updated = await users.UpdateAsync(user);
        if (!updated.Succeeded) return false;
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private async Task<bool> SendActivationAsync(ApplicationUser user, CancellationToken cancellationToken)
    {
        try
        {
            var token = await users.GenerateEmailConfirmationTokenAsync(user);
            var url = confirmation.Value.PublicBaseUrl.TrimEnd('/') + "/api/auth/confirm-email"
                + $"?userId={Uri.EscapeDataString(user.Id)}&token={Uri.EscapeDataString(Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token)))}";
            await email.SendEmailAsync(user.Email!, "Activate your CodyPlus account",
                EmailConfirmationTemplate.Render(user.FullName, url), cancellationToken);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            logger.LogWarning("Admin student activation email could not be sent.");
            return false;
        }
    }

    private async Task SendEmailChangeAsync(ApplicationUser user, string emailAddress, CancellationToken cancellationToken)
    {
        var token = await users.GenerateChangeEmailTokenAsync(user, emailAddress);
        var url = confirmation.Value.PublicBaseUrl.TrimEnd('/') + "/api/auth/confirm-admin-email"
            + $"?userId={Uri.EscapeDataString(user.Id)}&token={Uri.EscapeDataString(Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token)))}";
        await email.SendEmailAsync(emailAddress, "Confirm your CodyPlus email change",
            EmailConfirmationTemplate.Render(user.FullName, url), cancellationToken);
    }

    private static AdminStudentResponse ToResponse(string id, string name, string? email, DateTimeOffset? created,
        bool deactivated, int? stage, int xp, int count) => new()
    {
        Id = id, FullName = name, Email = email ?? string.Empty, CreatedAt = created,
        AccountStatus = deactivated ? "Deactivated" : "Active", CurrentStage = stage,
        TotalXp = xp, CompletedActivitiesCount = count
    };
}
