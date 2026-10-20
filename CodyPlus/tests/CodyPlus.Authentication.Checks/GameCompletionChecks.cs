using CodyPlus.BLL.Services.StudentProgress;
using CodyPlus.DAL.Data;
using CodyPlus.DAL.Models;
using CodyPlus.DAL.Repository;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

internal static class GameCompletionChecks
{
    public static async Task RunAsync()
    {
        var database = "CodyPlus_GameCompletion_" + Guid.NewGuid().ToString("N");
        var connection = $@"Server=(localdb)\CodyPlusLessonChecks;Database={database};Integrated Security=True;Encrypt=False";
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(connection).Options;
        await using var setup = new ApplicationDbContext(options);
        try
        {
            await setup.Database.EnsureCreatedAsync();
            setup.Users.AddRange(new ApplicationUser { Id = "student", UserName = "student" },
                new ApplicationUser { Id = "other", UserName = "other" }, new ApplicationUser { Id = "race", UserName = "race" });
            for (var stageOrder = 1; stageOrder <= 5; stageOrder++)
            {
                var stage = new Stage { Order = stageOrder };
                for (var activityOrder = 5; activityOrder >= 1; activityOrder--)
                {
                    stage.Activities.Add(new Activity
                    {
                        Order = activityOrder,
                        Type = (ActivityType)activityOrder,
                        XpReward = new[] { 10, 15, 20, 25, 30 }[activityOrder - 1]
                    });
                }
                setup.Stages.Add(stage);
            }
            await setup.SaveChangesAsync();
            var stages = await new StageRepository(setup).GetWithActivitiesAsync();
            var activities = stages.OrderBy(stage => stage.Order)
                .SelectMany(stage => stage.Activities.OrderBy(activity => activity.Order)).ToList();
            var games = activities.Where(activity => activity.Type == ActivityType.Game).ToList();
            async Task<GameCompletionStatus> Complete(string userId, int activityId)
            {
                await using var db = new ApplicationDbContext(options);
                return await Service(db).CompleteGameAsync(userId, activityId);
            }

            Check(await Complete("student", games[0].Id) == GameCompletionStatus.Locked, "missing prerequisites lock Game");
            Check(await Complete("student", activities[0].Id) == GameCompletionStatus.NotGame, "Lesson activity rejected as not Game");
            Check(await Complete("student", int.MaxValue) == GameCompletionStatus.ActivityNotFound, "unknown activity rejected");
            Check(await Complete("other", games[0].Id) == GameCompletionStatus.Locked, "another user has independent progress");

            // Seed only the already-completed prerequisites, leaving each target Game to the service.
            foreach (var activity in activities.Take(2))
            {
                setup.UserActivityProgresses.Add(new UserActivityProgress { UserId = "student", ActivityId = activity.Id });
                setup.UserActivityProgresses.Add(new UserActivityProgress { UserId = "race", ActivityId = activity.Id });
            }
            await setup.SaveChangesAsync();
            Check(await Complete("student", games[0].Id) == GameCompletionStatus.Completed, "first Game completion recorded");
            Check(await Complete("student", games[0].Id) == GameCompletionStatus.AlreadyCompleted, "duplicate Game completion is idempotent");
            var progress = await Service(setup).GetProgressAsync("student");
            Check(progress.TotalXp == 45 && progress.CompletedActivitiesCount == 3, "catalog rewards award Game 20 XP once");
            Check(progress.Stages[0].Activities[3].Type == ActivityType.CodingChallenge
                && progress.Stages[0].Activities[3].IsUnlocked, "Game completion unlocks next Coding Challenge");

            for (var index = 2; index < activities.Count; index++)
            {
                if (activities[index].Type == ActivityType.Game)
                {
                    var expected = activities[index].Id == games[0].Id
                        ? GameCompletionStatus.AlreadyCompleted
                        : GameCompletionStatus.Completed;
                    Check(await Complete("student", activities[index].Id) == expected,
                        $"Game in stage {activities[index].StageId} completes using catalog order");
                }
                else
                {
                    setup.UserActivityProgresses.Add(new UserActivityProgress
                    {
                        UserId = "student",
                        ActivityId = activities[index].Id
                    });
                    await setup.SaveChangesAsync();
                }
            }
            var completedProgress = await Service(setup).GetProgressAsync("student");
            Check(games.All(game => completedProgress.Stages.SelectMany(stage => stage.Activities)
                .Single(activity => activity.ActivityId == game.Id).IsCompleted), "Game completion works across all five stages");
            Check(completedProgress.TotalXp == activities.Sum(activity => activity.XpReward), "overall XP remains derived from catalog records");
            Check(await setup.UserActivityProgresses.CountAsync(row => row.UserId == "student" && games.Select(game => game.Id).Contains(row.ActivityId)) == 5,
                "exactly one completion row per Game activity");

            var gate = new InsertGate();
            var racingOptions = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(connection).AddInterceptors(gate).Options;
            await using (var first = new ApplicationDbContext(racingOptions))
            await using (var second = new ApplicationDbContext(racingOptions))
            {
                var results = await Task.WhenAll(
                    Service(first).CompleteGameAsync("race", games[0].Id),
                    Service(second).CompleteGameAsync("race", games[0].Id));
                Check(results.Count(result => result == GameCompletionStatus.Completed) == 1
                    && results.Count(result => result == GameCompletionStatus.AlreadyCompleted) == 1,
                    "concurrent SQL Game requests create only one completion");
                Check(!first.ChangeTracker.Entries<UserActivityProgress>().Any(entry => entry.State == EntityState.Added)
                    && !second.ChangeTracker.Entries<UserActivityProgress>().Any(entry => entry.State == EntityState.Added),
                    "duplicate SQL insert leaves both DbContexts safe");
            }
            Check(await setup.UserActivityProgresses.CountAsync(row => row.UserId == "race" && row.ActivityId == games[0].Id) == 1
                && (await Service(setup).GetProgressAsync("race")).TotalXp == 45,
                "concurrent request cannot award duplicate Game XP");
        }
        finally
        {
            await setup.Database.EnsureDeletedAsync();
        }
    }

    private static StudentProgressService Service(ApplicationDbContext db)
    {
        return new StudentProgressService(new StageRepository(db), new UserActivityProgressRepository(db));
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) { throw new Exception("FAIL Game completion: " + message); }
        Console.WriteLine("PASS Game completion: " + message);
    }

    private sealed class InsertGate : SaveChangesInterceptor
    {
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrivals;
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData data,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (data.Context!.ChangeTracker.Entries<UserActivityProgress>().Any(entry => entry.State == EntityState.Added))
            {
                if (Interlocked.Increment(ref _arrivals) == 2) { _ready.TrySetResult(); }
                await _ready.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            }
            return result;
        }
    }
}
