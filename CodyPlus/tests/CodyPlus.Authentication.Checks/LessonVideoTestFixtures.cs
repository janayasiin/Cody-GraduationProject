using CodyPlus.BLL.Services.Lessons;
using CodyPlus.BLL.Services.StudentProgress;
using CodyPlus.DAL.Data;
using CodyPlus.DAL.Models;
using CodyPlus.DAL.Repository;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

internal static class LessonVideoTestFixtures
{
    public static LessonVideoOptions Videos() => new()
    {
        Stages = new Dictionary<int, LessonVideoDefinition>
        {
            [1] = new() { YouTubeVideoId = "7gjpcyBICwM", DurationSeconds = 137 },
            [2] = new() { YouTubeVideoId = "Mu1BR10QlCU", DurationSeconds = 172 },
            [3] = new() { YouTubeVideoId = "yI4Bm7qbxxQ", DurationSeconds = 216 },
            [4] = new() { YouTubeVideoId = "LizyTJ18-tE", DurationSeconds = 238 },
            [5] = new() { YouTubeVideoId = "z9wPai7Ox54", DurationSeconds = 191 }
        }
    };

    public static void Register(IServiceCollection services)
    {
        services.TryAddScoped<ILessonVideoProgressRepository, LessonVideoProgressRepository>();
        services.AddSingleton<IOptions<LessonVideoOptions>>(Options.Create(Videos()));
    }

    public static StudentProgressService Progress(ApplicationDbContext db) =>
        new(new StageRepository(db), new UserActivityProgressRepository(db), new LessonVideoProgressRepository(db), Options.Create(Videos()));

    // Only test fixture data: do not bypass the production completion gate.
    public static async Task CoverageAsync(ApplicationDbContext db, string userId, int activityId)
    {
        var activity = await db.Activities.Include(item => item.Stage).SingleAsync(item => item.Id == activityId);
        var video = Videos().Stages[activity.Stage.Order];
        var json = LessonVideoRanges.Write([new(0, video.DurationSeconds)]);
        if (await db.UserLessonVideoProgresses.AnyAsync(row => row.UserId == userId && row.ActivityId == activityId)) return;
        if (db.Database.IsSqlServer())
        {
            db.UserLessonVideoProgresses.Add(new UserLessonVideoProgress
            { UserId = userId, ActivityId = activityId, YouTubeVideoId = video.YouTubeVideoId, WatchedRangesJson = json });
            await db.SaveChangesAsync();
        }
        else
        {
            // SQLite has no SQL Server rowversion generator. Fixture insertion supplies a value;
            // real merge/concurrency tests run on SQL Server, not this fixture path.
            var version = Guid.NewGuid().ToByteArray();
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO UserLessonVideoProgresses (UserId, ActivityId, YouTubeVideoId, WatchedRangesJson, RowVersion) VALUES ({userId}, {activityId}, {video.YouTubeVideoId}, {json}, {version})");
        }
    }
}
