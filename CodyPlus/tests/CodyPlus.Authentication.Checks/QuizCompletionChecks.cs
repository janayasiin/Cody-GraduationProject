using CodyPlus.BLL.Mapping;
using CodyPlus.BLL.Services.Achievements;
using CodyPlus.BLL.Services.StudentProgress;
using CodyPlus.DAL.Data;
using CodyPlus.DAL.Models;
using CodyPlus.DAL.Repository;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

internal static class QuizCompletionChecks
{
    public static async Task RunAsync()
    {
        MapsterConfig.RegisterMappings();
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options;
        await using var db = new ApplicationDbContext(options);
        await db.Database.EnsureCreatedAsync();
        foreach (var id in new[] { "quiz-student", "other", "inconsistent" })
        {
            db.Users.Add(new ApplicationUser { Id = id, UserName = id });
        }
        int[] rewards = [10, 15, 20, 25, 30];
        var stages = new List<Stage>();
        for (var order = 1; order <= 5; order++)
        {
            var stage = new Stage { Id = order * 17, Order = order };
            for (var index = 1; index <= 5; index++)
            {
                stage.Activities.Add(new Activity { Id = order * 101 + index * 7, StageId = stage.Id,
                    Order = index, Type = (ActivityType)index, XpReward = rewards[index - 1] });
            }
            stages.Add(stage);
            db.Stages.Add(stage);
        }
        await db.SaveChangesAsync();
        var repository = new UserActivityProgressRepository(db);
        var inner = new StudentProgressService(new StageRepository(db), repository,
            new LessonVideoProgressRepository(db), Microsoft.Extensions.Options.Options.Create(LessonVideoTestFixtures.Videos()));
        var awards = new AchievementService(inner, repository, new UserAchievementRepository(db), new UserLoginDayRepository(db));
        IStudentProgressService service = new AchievementProgressService(inner, awards, NullLogger<AchievementProgressService>.Instance);
        var firstQuiz = stages[0].Activities.Single(a => a.Type == ActivityType.Quiz);
        Check(await service.CompleteQuizAsync("quiz-student", -1) == QuizCompletionStatus.ActivityNotFound, "missing activity");
        foreach (var activity in stages[0].Activities.Where(a => a.Type != ActivityType.Quiz))
        {
            Check(await service.CompleteQuizAsync("quiz-student", activity.Id) == QuizCompletionStatus.NotQuiz, "wrong activity type");
        }
        Check(await service.CompleteQuizAsync("quiz-student", firstQuiz.Id) == QuizCompletionStatus.Locked, "missing prerequisites lock Quiz");
        db.UserActivityProgresses.Add(new UserActivityProgress { UserId = "inconsistent", ActivityId = stages[1].Activities.Single(a => a.Order == 4).Id });
        await db.SaveChangesAsync();
        Check(await service.CompleteQuizAsync("inconsistent", stages[1].Activities.Single(a => a.Order == 5).Id) == QuizCompletionStatus.Locked,
            "historical later completion cannot bypass earlier stages");
        var before = DateTimeOffset.UtcNow;
        foreach (var stage in stages)
        {
            foreach (var prerequisite in stage.Activities.Where(a => a.Order < 5))
            {
                db.UserActivityProgresses.Add(new UserActivityProgress { UserId = "quiz-student", ActivityId = prerequisite.Id });
            }
            await db.SaveChangesAsync();
            var quiz = stage.Activities.Single(a => a.Type == ActivityType.Quiz);
            Check(await service.CompleteQuizAsync("quiz-student", quiz.Id) == QuizCompletionStatus.Completed, "Quiz completes at stage " + stage.Order);
            var progress = await service.GetProgressAsync("quiz-student");
            Check(progress.TotalXp == stage.Order * 100 && progress.CompletedActivitiesCount == stage.Order * 5,
                "configured Quiz XP added once and stage complete");
            Check(progress.Stages[stage.Order - 1].ProgressPercentage == 100, "stage percentage");
            if (stage.Order < 5)
            {
                Check(progress.Stages[stage.Order].Activities[0].IsUnlocked, "next stage Lesson unlocks");
            }
            Check(await service.CompleteQuizAsync("quiz-student", quiz.Id) == QuizCompletionStatus.AlreadyCompleted, "idempotent repeat");
            Check(await db.UserActivityProgresses.CountAsync(p => p.UserId == "quiz-student" && p.ActivityId == quiz.Id) == 1,
                "one persisted completion row");
            Check((await service.GetProgressAsync("quiz-student")).TotalXp == stage.Order * 100, "repeat adds no XP");
        }
        var stored = await db.UserActivityProgresses.SingleAsync(p => p.UserId == "quiz-student" && p.ActivityId == firstQuiz.Id);
        Check(stored.CompletedAt >= before && stored.CompletedAt <= DateTimeOffset.UtcNow, "server-generated completion timestamp");
        var earned = await awards.GetAsync("quiz-student");
        Check(earned.Achievements.Single(a => a.Code == "StageOneComplete").IsEarned
            && earned.Achievements.Single(a => a.Code == "CodyPlusLegend").IsEarned, "Quiz completion triggers existing achievement evaluation");
        Check(await service.CompleteQuizAsync("other", firstQuiz.Id) == QuizCompletionStatus.Locked
            && (await service.GetProgressAsync("other")).TotalXp == 0, "ownership and independent progress");
        foreach (var prerequisite in stages[0].Activities.Where(a => a.Order < 5))
        {
            db.UserActivityProgresses.Add(new UserActivityProgress { UserId = "other", ActivityId = prerequisite.Id });
        }
        await db.SaveChangesAsync();
        Check(await service.CompleteQuizAsync("other", firstQuiz.Id) == QuizCompletionStatus.Completed
            && (await service.GetProgressAsync("other")).TotalXp == 100, "second student can complete own Quiz independently");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception("FAIL Quiz: " + message);
        }
        Console.WriteLine("PASS Quiz: " + message);
    }
}
