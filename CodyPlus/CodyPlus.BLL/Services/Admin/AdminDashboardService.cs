using System.Data;
using CodyPlus.DAL.Data;
using CodyPlus.DAL.DTOs.Admin;
using Microsoft.EntityFrameworkCore;

namespace CodyPlus.BLL.Services.Admin;

public sealed class AdminDashboardService(ApplicationDbContext db) : IAdminDashboardService
{
    private static readonly string[] StageNames =
    ["المقدمة والتعليمات", "المتغيرات", "الشروط", "الحلقات التكرارية", "المصفوفات"];

    public async Task<AdminDashboardResponse> GetAsync(CancellationToken cancellationToken = default)
    {
        // Keep all counts consistent if accounts or progress change during this read.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var stages = await db.Stages.AsNoTracking().OrderBy(stage => stage.Order)
            .Select(stage => new { stage.Id, stage.Order, ActivityCount = stage.Activities.Count })
            .ToListAsync(cancellationToken);
        if (stages.Count != 5 || !stages.Select(stage => stage.Order).SequenceEqual(Enumerable.Range(1, 5))
            || stages.Any(stage => stage.ActivityCount != 5))
            throw new InvalidOperationException("The learning activity catalog is incomplete or incorrectly configured.");

        var students = AdminStudentQueries.Students(db).Where(user => !user.IsDeactivated);
        var total = await students.CountAsync(cancellationToken);
        var notStarted = await students.CountAsync(user => !db.UserActivityProgresses.Any(progress =>
            progress.UserId == user.Id && db.Activities.Any(activity => activity.Id == progress.ActivityId)), cancellationToken);
        var completedStage = await students.CountAsync(user => db.Stages.Any(stage =>
            stage.Activities.Any() && !stage.Activities.Any(activity => !db.UserActivityProgresses.Any(progress =>
                progress.UserId == user.Id && progress.ActivityId == activity.Id))), cancellationToken);

        var distribution = new List<AdminStageDistributionResponse>();
        foreach (var stage in stages)
        {
            var order = stage.Order;
            var stageId = stage.Id;
            // Current stage = first incomplete stage after all earlier stages are complete.
            // Fully completed students stay in the final bucket.
            var count = await students.CountAsync(user =>
                !db.Activities.Any(activity => db.Stages.Any(earlier => earlier.Id == activity.StageId && earlier.Order < order)
                    && !db.UserActivityProgresses.Any(progress => progress.UserId == user.Id && progress.ActivityId == activity.Id))
                && (order == 5 || db.Activities.Any(activity => activity.StageId == stageId
                    && !db.UserActivityProgresses.Any(progress => progress.UserId == user.Id && progress.ActivityId == activity.Id))),
                cancellationToken);
            distribution.Add(new AdminStageDistributionResponse
            { StageId = stageId, StageName = StageNames[order - 1], StudentCount = count });
        }
        await transaction.CommitAsync(cancellationToken);
        return new AdminDashboardResponse
        {
            TotalStudents = total, NotStartedStudents = notStarted,
            StudentsCompletedAtLeastOneStage = completedStage, StageDistribution = distribution
        };
    }
}
