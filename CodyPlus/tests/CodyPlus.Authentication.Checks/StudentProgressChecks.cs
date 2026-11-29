using System.Reflection;
using System.Text.Json;
using CodyPlus.BLL.Mapping;
using CodyPlus.BLL.Services.StudentProgress;
using CodyPlus.DAL.Models;
using CodyPlus.DAL.Repository;

internal static class StudentProgressChecks
{
    public static async Task RunAsync()
    {
        MapsterConfig.RegisterMappings();
        var stages = CreateCatalog();
        var completions = new List<UserActivityProgress>();
        using var cancellation = new CancellationTokenSource();
        var stageRepository = DispatchProxy.Create<IStageRepository, ProgressRepositoryStub>();
        var progressRepository = DispatchProxy.Create<IUserActivityProgressRepository, ProgressRepositoryStub>();
        ((ProgressRepositoryStub)(object)stageRepository).Call = (method, arguments) =>
        {
            Check(method == "GetWithActivitiesAsync" && Equals(arguments![0], cancellation.Token), "stage query/token");
            return Task.FromResult(stages);
        };
        ((ProgressRepositoryStub)(object)progressRepository).Call = (method, arguments) =>
        {
            Check(method == "GetCompletedActivitiesAsync" && Equals(arguments![0], "student")
                && Equals(arguments[1], cancellation.Token), "user filter/token");
            return Task.FromResult(completions);
        };
        var service = new StudentProgressService(stageRepository, progressRepository,
            DispatchProxy.Create<ILessonVideoProgressRepository, ProgressRepositoryStub>(),
            Microsoft.Extensions.Options.Options.Create(LessonVideoTestFixtures.Videos()));
        var ordered = stages.OrderBy(stage => stage.Order)
            .SelectMany(stage => stage.Activities.OrderBy(activity => activity.Order)).ToList();

        for (var count = 0; count <= 25; count++)
        {
            completions = ordered.Take(count).Select(Completion).ToList();
            var result = await service.GetProgressAsync("student", cancellation.Token);
            Check(result.TotalXp == ordered.Take(count).Sum(activity => activity.XpReward)
                && result.CompletedActivitiesCount == count, "sequential totals");
            Check(result.Stages.Select(stage => stage.Order).SequenceEqual(Enumerable.Range(1, 5)), "stage order");
            var activities = result.Stages.SelectMany(stage => stage.Activities).ToList();
            Check(activities.Select(activity => activity.ActivityId).SequenceEqual(ordered.Select(activity => activity.Id)), "activity order");
            for (var index = 0; index < activities.Count; index++)
            {
                Check(activities[index].IsCompleted == (index < count)
                    && activities[index].IsUnlocked == (index <= count), "strict sequential unlocking");
            }
            foreach (var stage in result.Stages)
            {
                var expected = Math.Clamp(count - (stage.Order - 1) * 5, 0, 5);
                Check(stage.CompletedActivitiesCount == expected && stage.ProgressPercentage == expected * 20
                    && stage.ProgressPercentage <= 100, "stage percentages");
            }
            Check(JsonSerializer.Serialize(activities).Contains("\"Type\":\"Lesson\""), "string enum");
        }
        Console.WriteLine("PASS: progress across all 26 sequential states, stage boundaries, totals, percentages, nonsequential IDs, sorting, string enums and cancellation forwarding.");

        foreach (var laterIndex in new[] { 2, 4, 9 })
        {
            completions = [Completion(ordered[laterIndex])];
            var result = await service.GetProgressAsync("student", cancellation.Token);
            var activities = result.Stages.SelectMany(stage => stage.Activities).ToList();
            for (var index = 0; index < activities.Count; index++)
            {
                Check(activities[index].IsUnlocked == (index == 0 || index == laterIndex),
                    "isolated Game/Quiz cannot bypass earlier gaps");
            }
            Check(activities[laterIndex].IsCompleted, "historical completion retained");
        }
        // A gap must remain blocking even when its immediate successor is completed.
        completions = [Completion(ordered[0]), Completion(ordered[2]), Completion(ordered[3]), Completion(ordered[4])];
        var gap = await service.GetProgressAsync("student", cancellation.Token);
        Check(gap.Stages[0].Activities[1].IsUnlocked && !gap.Stages[1].Activities[0].IsUnlocked, "missing Puzzle blocks next stage");
        Console.WriteLine("PASS: isolated Game/Quiz completions and internal gaps cannot unlock later incomplete content.");

        completions = [Completion(ordered[0]), Completion(ordered[0]), new() { ActivityId = -999, UserId = "student" }];
        // Deliberately unreliable completion navigation: XP must come from the catalog.
        completions[0].Activity = new Activity { XpReward = 9999 };
        var duplicates = await service.GetProgressAsync("student", cancellation.Token);
        Check(duplicates.TotalXp == 10 && duplicates.CompletedActivitiesCount == 1
            && duplicates.Stages[0].CompletedActivitiesCount == 1 && duplicates.Stages[0].ProgressPercentage == 20,
            "duplicates/unknown IDs/navigation XP ignored");
        Console.WriteLine("PASS: duplicate and unknown completion IDs ignored; XP uses catalog rewards.");

        var malformedCases = new (string Name, Action<List<Stage>> Change)[]
        {
            ("missing stage", catalog => catalog.RemoveAt(0)),
            ("duplicate stage order", catalog => catalog[0].Order = catalog[1].Order),
            ("duplicate stage ID", catalog => catalog[0].Id = catalog[1].Id),
            ("missing activity", catalog => catalog[0].Activities.Remove(catalog[0].Activities.First())),
            ("empty stage", catalog => catalog[0].Activities.Clear()),
            ("extra activity", catalog => catalog[0].Activities.Add(new Activity { Id = 9999, StageId = catalog[0].Id, Order = 6 })),
            ("duplicate activity order", catalog => catalog[0].Activities.First().Order = catalog[0].Activities.Last().Order),
            ("duplicate activity type", catalog => catalog[0].Activities.First().Type = ActivityType.Lesson),
            ("incorrect type order", catalog =>
            {
                var lesson = catalog[0].Activities.Single(activity => activity.Type == ActivityType.Lesson);
                var puzzle = catalog[0].Activities.Single(activity => activity.Type == ActivityType.Puzzle);
                lesson.Type = ActivityType.Puzzle;
                puzzle.Type = ActivityType.Lesson;
            }),
            ("duplicate activity ID", catalog => catalog[0].Activities.First().Id = catalog[1].Activities.First().Id),
            ("wrong stage relationship", catalog => catalog[0].Activities.First().StageId = catalog[1].Id),
            ("negative XP", catalog => catalog[0].Activities.First().XpReward = -1)
        };
        foreach (var (name, change) in malformedCases)
        {
            stages = CreateCatalog();
            change(stages);
            var rejected = false;
            try
            {
                await service.GetProgressAsync("student", cancellation.Token);
            }
            catch (InvalidOperationException exception)
            {
                rejected = exception.Message == "The learning activity catalog is incomplete or incorrectly configured.";
            }
            Check(rejected, "controlled failure: " + name);
        }
        Console.WriteLine("PASS: malformed catalogs rejected, including missing/empty stages, duplicates, invalid order/type, relationships and negative XP.");

        stages = [];
        var empty = await service.GetProgressAsync("student", cancellation.Token);
        Check(empty.Stages.Count == 0 && empty.TotalXp == 0 && empty.CompletedActivitiesCount == 0,
            "empty catalog ignores all completion records");
        Console.WriteLine("PASS: empty catalog returns zero totals safely. Student progress checks use no database.");
    }

    private static List<Stage> CreateCatalog()
    {
        var stages = new List<Stage>();
        for (var stageOrder = 1; stageOrder <= 5; stageOrder++)
        {
            var stage = new Stage { Id = stageOrder * 13 + 100, Order = stageOrder };
            for (var activityOrder = 5; activityOrder >= 1; activityOrder--)
            {
                stage.Activities.Add(new Activity
                {
                    Id = stageOrder * 103 + activityOrder * 7, StageId = stage.Id,
                    Order = activityOrder, Type = (ActivityType)activityOrder,
                    XpReward = new[] { 10, 15, 20, 25, 30 }[activityOrder - 1]
                });
            }
            stages.Insert(0, stage);
        }
        return stages;
    }

    private static UserActivityProgress Completion(Activity activity)
    {
        return new UserActivityProgress { UserId = "student", ActivityId = activity.Id, Activity = activity };
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception("FAIL: Student progress: " + message);
        }
    }
}

// Only the two read methods are supported; unexpected repository calls fail the checks.
public class ProgressRepositoryStub : DispatchProxy
{
    public Func<string, object?[]?, object?> Call { get; set; } = null!;

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        return Call(targetMethod!.Name, args);
    }
}
