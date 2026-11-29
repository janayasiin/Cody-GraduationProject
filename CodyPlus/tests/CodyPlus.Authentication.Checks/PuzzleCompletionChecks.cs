using CodyPlus.BLL.Services.StudentProgress;
using CodyPlus.DAL.Data;
using CodyPlus.DAL.Models;
using CodyPlus.DAL.Repository;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

internal static class PuzzleCompletionChecks
{
    public static async Task RunAsync()
    {
        var database = "CodyPlus_PuzzleCompletion_" + Guid.NewGuid().ToString("N");
        var connection = $@"Server=(localdb)\CodyPlusLessonChecks;Database={database};Integrated Security=True;Encrypt=False";
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(connection).Options;
        await using var setup = new ApplicationDbContext(options);
        try
        {
            await setup.Database.EnsureCreatedAsync();
            setup.Users.AddRange(new ApplicationUser { Id = "a", UserName = "a" },
                new ApplicationUser { Id = "b", UserName = "b" }, new ApplicationUser { Id = "race", UserName = "race" });
            for (var order = 1; order <= 5; order++)
            {
                var stage = new Stage { Order = order };
                for (var index = 5; index >= 1; index--)
                {
                    stage.Activities.Add(new Activity { Order = index, Type = (ActivityType)index,
                        XpReward = new[] { 10, 15, 20, 25, 30 }[index - 1] });
                }
                setup.Stages.Add(stage);
            }
            await setup.SaveChangesAsync();
            var catalog = await new StageRepository(setup).GetWithActivitiesAsync();
            var ordered = catalog.OrderBy(s => s.Order).SelectMany(s => s.Activities.OrderBy(a => a.Order)).ToList();
            var lesson = ordered[0].Id;
            var puzzle = ordered[1].Id;
            async Task<PuzzleCompletionStatus> Complete(string user, int id)
            {
                await using var db = new ApplicationDbContext(options);
                return await Service(db).CompletePuzzleAsync(user, id);
            }
            Check(await Complete("a", puzzle) == PuzzleCompletionStatus.Locked, "missing Lesson locks Puzzle");
            Check(await Complete("a", lesson) == PuzzleCompletionStatus.NotPuzzle, "wrong type");
            Check(await Complete("a", int.MaxValue) == PuzzleCompletionStatus.ActivityNotFound, "unknown activity");
            // Inconsistent history cannot bypass missing prerequisites.
            setup.UserActivityProgresses.Add(new UserActivityProgress { UserId = "b", ActivityId = ordered[4].Id });
            await setup.SaveChangesAsync();
            Check(await Complete("b", ordered[6].Id) == PuzzleCompletionStatus.Locked, "historical Quiz cannot bypass gaps");
            foreach (var user in new[] { "a", "race" })
            {
                await LessonVideoTestFixtures.CoverageAsync(setup, user, lesson);
                Check(await Service(setup).CompleteLessonAsync(user, lesson) == LessonCompletionStatus.Completed, "Lesson behavior preserved");
            }
            var before = DateTimeOffset.UtcNow;
            Check(await Complete("a", puzzle) == PuzzleCompletionStatus.Completed, "first completion without question content");
            Check(await Complete("a", puzzle) == PuzzleCompletionStatus.AlreadyCompleted, "idempotent repeat");
            var saved = await setup.UserActivityProgresses.AsNoTracking().SingleAsync(p => p.UserId == "a" && p.ActivityId == puzzle);
            Check(saved.CompletedAt >= before && saved.CompletedAt <= DateTimeOffset.UtcNow && saved.CompletedAt.Offset == TimeSpan.Zero, "server UTC timestamp");
            Check(await Complete("b", puzzle) == PuzzleCompletionStatus.Locked, "other user's completion grants no access");
            var progress = await Service(setup).GetProgressAsync("a");
            Check(progress.TotalXp == 25 && progress.CompletedActivitiesCount == 2 && progress.Stages[0].Activities[2].IsUnlocked, "15 XP once and Game unlocked");

            var gate = new InsertGate();
            var raceOptions = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(connection).AddInterceptors(gate).Options;
            await using (var first = new ApplicationDbContext(raceOptions))
            await using (var second = new ApplicationDbContext(raceOptions))
            {
                var results = await Task.WhenAll(Service(first).CompletePuzzleAsync("race", puzzle), Service(second).CompletePuzzleAsync("race", puzzle));
                Check(results.Count(r => r == PuzzleCompletionStatus.Completed) == 1 && results.Count(r => r == PuzzleCompletionStatus.AlreadyCompleted) == 1, "concurrent real SQL inserts safe");
                Check(!first.ChangeTracker.Entries<UserActivityProgress>().Any(e => e.State == EntityState.Added)
                    && !second.ChangeTracker.Entries<UserActivityProgress>().Any(e => e.State == EntityState.Added), "duplicate insert detached");
                await first.SaveChangesAsync();
                await second.SaveChangesAsync();
            }
            Check(await setup.UserActivityProgresses.CountAsync(p => p.UserId == "race" && p.ActivityId == puzzle) == 1
                && (await Service(setup).GetProgressAsync("race")).TotalXp == 25, "concurrency cannot duplicate XP");
            // Fixture-only completion of other activity types proves the same method works for every stage.
            foreach (var activity in ordered.Skip(2))
            {
                if (activity.Type == ActivityType.Puzzle)
                {
                    Check(await Complete("a", activity.Id) == PuzzleCompletionStatus.Completed, "Puzzle completes across all five stages");
                }
                else
                {
                    setup.UserActivityProgresses.Add(new UserActivityProgress { UserId = "a", ActivityId = activity.Id });
                    await setup.SaveChangesAsync();
                }
            }
            Check((await Service(setup).GetProgressAsync("a")).TotalXp == 500, "catalog XP total");
            Check(await setup.PuzzleQuestions.CountAsync() == 0 && await setup.UserPuzzleQuestionProgresses.CountAsync() == 0,
                "completion never requires or writes legacy question data");
        }
        finally
        {
            await setup.Database.EnsureDeletedAsync();
        }
    }

    private static StudentProgressService Service(ApplicationDbContext db)
    {
        return LessonVideoTestFixtures.Progress(db);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) { throw new Exception("FAIL Puzzle completion: " + message); }
        Console.WriteLine("PASS Puzzle completion: " + message);
    }

    private sealed class InsertGate : SaveChangesInterceptor
    {
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrivals;
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData data,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (data.Context!.ChangeTracker.Entries<UserActivityProgress>().Any(e => e.State == EntityState.Added))
            {
                if (Interlocked.Increment(ref _arrivals) == 2) { _ready.TrySetResult(); }
                await _ready.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            }
            return result;
        }
    }
}
