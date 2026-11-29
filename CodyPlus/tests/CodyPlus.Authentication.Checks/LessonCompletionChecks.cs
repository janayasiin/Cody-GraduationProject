using CodyPlus.BLL.Services.StudentProgress;
using CodyPlus.DAL.Data;
using CodyPlus.DAL.Models;
using CodyPlus.DAL.Repository;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

internal static class LessonCompletionChecks
{
    public static async Task RunAsync()
    {
        // Prerequisite: sqllocaldb create CodyPlusLessonChecks -s
        // Never read deployment settings or use the existing development database.
        var database = "CodyPlus_LessonChecks_" + Guid.NewGuid().ToString("N");
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer($@"Server=(localdb)\CodyPlusLessonChecks;Database={database};Integrated Security=True;Encrypt=False")
            .Options;
        await using var setup = new ApplicationDbContext(options);
        try
        {
            await setup.Database.EnsureCreatedAsync();
            setup.Users.AddRange(
                new ApplicationUser { Id = "a", UserName = "a" },
                new ApplicationUser { Id = "b", UserName = "b" },
                new ApplicationUser { Id = "race", UserName = "race" });
            for (var order = 1; order <= 5; order++)
            {
                var stage = new Stage { Order = order };
                for (var activityOrder = 1; activityOrder <= 5; activityOrder++)
                {
                    stage.Activities.Add(new Activity
                    {
                        Order = activityOrder, Type = (ActivityType)activityOrder,
                        XpReward = new[] { 10, 15, 20, 25, 30 }[activityOrder - 1]
                    });
                }
                setup.Stages.Add(stage);
            }
            await setup.SaveChangesAsync();
            var catalog = await new StageRepository(setup).GetWithActivitiesAsync();
            var lesson = catalog[0].Activities.Single(activity => activity.Type == ActivityType.Lesson).Id;
            var laterLesson = catalog[1].Activities.Single(activity => activity.Type == ActivityType.Lesson).Id;
            var puzzle = catalog[0].Activities.Single(activity => activity.Type == ActivityType.Puzzle).Id;
            using var cancellation = new CancellationTokenSource();

            async Task<LessonCompletionStatus> Complete(string user, int activity)
            {
                await using var db = new ApplicationDbContext(options);
                return await Service(db).CompleteLessonAsync(user, activity, cancellation.Token);
            }
            var before = DateTimeOffset.UtcNow;
            foreach (var user in new[] { "a", "b", "race" })
                await LessonVideoTestFixtures.CoverageAsync(setup, user, lesson);
            Check(await Complete("a", lesson) == LessonCompletionStatus.Completed, "first Lesson completed");
            var stored = await setup.UserActivityProgresses.AsNoTracking().SingleAsync(p => p.UserId == "a");
            Check(stored.ActivityId == lesson && stored.CompletedAt.Offset == TimeSpan.Zero
                && stored.CompletedAt >= before && stored.CompletedAt <= DateTimeOffset.UtcNow, "server UTC completion timestamp");
            Check(await Complete("a", lesson) == LessonCompletionStatus.AlreadyCompleted, "repeat idempotent");
            Check(await Complete("a", laterLesson) == LessonCompletionStatus.Locked, "later Lesson locked");
            Check(await Complete("a", puzzle) == LessonCompletionStatus.NotLesson, "non-Lesson rejected");
            Check(await Complete("a", int.MaxValue) == LessonCompletionStatus.ActivityNotFound, "unknown activity rejected");

            // Insert historical test fixtures directly; production only completes Lessons.
            var quiz = catalog[0].Activities.Single(activity => activity.Type == ActivityType.Quiz);
            setup.UserActivityProgresses.Add(new UserActivityProgress { UserId = "a", ActivityId = quiz.Id });
            await setup.SaveChangesAsync();
            Check(await Complete("a", laterLesson) == LessonCompletionStatus.Locked, "historical Quiz cannot bypass gaps");

            Check(await Complete("b", lesson) == LessonCompletionStatus.Completed, "second user independent");
            await using (var read = new ApplicationDbContext(options))
            {
                var progress = await Service(read).GetProgressAsync("b");
                Check(progress.TotalXp == 10 && progress.CompletedActivitiesCount == 1
                    && progress.Stages[0].Activities[1].IsUnlocked
                    && !progress.Stages[0].Activities[2].IsUnlocked, "derived XP and next activity unlocking");
            }
            Check(await setup.UserActivityProgresses.CountAsync(p => p.ActivityId == lesson) == 2, "one record per user");

            foreach (var activity in catalog[0].Activities.Where(a => a.Type is ActivityType.Puzzle or ActivityType.Game or ActivityType.CodingChallenge))
            {
                setup.UserActivityProgresses.Add(new UserActivityProgress { UserId = "a", ActivityId = activity.Id });
            }
            await setup.SaveChangesAsync();
            await LessonVideoTestFixtures.CoverageAsync(setup, "a", laterLesson);
            Check(await Complete("a", laterLesson) == LessonCompletionStatus.Completed, "next Lesson after all prerequisites");

            // Both requests finish their reads before either INSERT proceeds.
            var gate = new ConcurrentInsertGate();
            var raceOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseSqlServer($@"Server=(localdb)\CodyPlusLessonChecks;Database={database};Integrated Security=True;Encrypt=False")
                .AddInterceptors(gate).Options;
            await using (var first = new ApplicationDbContext(raceOptions))
            await using (var second = new ApplicationDbContext(raceOptions))
            {
                var results = await Task.WhenAll(
                    Service(first).CompleteLessonAsync("race", lesson),
                    Service(second).CompleteLessonAsync("race", lesson));
                Check(results.Count(r => r == LessonCompletionStatus.Completed) == 1
                    && results.Count(r => r == LessonCompletionStatus.AlreadyCompleted) == 1,
                    "concurrent SQL Server INSERTs: one created, one already completed");
                Check(!first.ChangeTracker.Entries<UserActivityProgress>().Any(e => e.State == EntityState.Added)
                    && !second.ChangeTracker.Entries<UserActivityProgress>().Any(e => e.State == EntityState.Added),
                    "failed duplicate INSERT detached");
                await first.SaveChangesAsync();
                await second.SaveChangesAsync();
            }
            Check(await setup.UserActivityProgresses.CountAsync(p => p.UserId == "race") == 1, "unique index prevents duplicates");
            await using (var read = new ApplicationDbContext(options))
            {
                var progress = await Service(read).GetProgressAsync("race");
                Check(progress.TotalXp == 10 && progress.CompletedActivitiesCount == 1, "concurrent completion awards XP once");
            }

            // Non-duplicate relational failures must still propagate.
            await using (var invalid = new ApplicationDbContext(options))
            {
                var rejected = false;
                try
                {
                    await new UserActivityProgressRepository(invalid).TryCreateAsync(
                        new UserActivityProgress { UserId = "nonexistent-user", ActivityId = lesson });
                }
                catch (DbUpdateException)
                {
                    rejected = true;
                }
                Check(rejected, "foreign-key failure is not swallowed as a duplicate");
            }
            Console.WriteLine("PASS: Lesson completion relational checks used a disposable SQL Server LocalDB database only.");
        }
        finally
        {
            await setup.Database.EnsureDeletedAsync();
        }
    }

    private static StudentProgressService Service(ApplicationDbContext context)
    {
        return LessonVideoTestFixtures.Progress(context);
    }

    private static void Check(bool value, string message)
    {
        if (!value)
        {
            throw new Exception("FAIL: Lesson completion: " + message);
        }
        Console.WriteLine("PASS: Lesson completion: " + message);
    }

    private sealed class ConcurrentInsertGate : SaveChangesInterceptor
    {
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrivals;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<UserActivityProgress>().Any(entry => entry.State == EntityState.Added))
            {
                if (Interlocked.Increment(ref _arrivals) == 2)
                {
                    _ready.TrySetResult();
                }
                await _ready.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            }
            return result;
        }
    }
}
