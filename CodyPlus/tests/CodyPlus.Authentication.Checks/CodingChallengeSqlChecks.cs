using CodyPlus.BLL.Services.CodingChallenges;
using CodyPlus.BLL.Services.StudentProgress;
using CodyPlus.DAL.Data;
using CodyPlus.DAL.DTOs.CodingChallenges;
using CodyPlus.DAL.Models;
using CodyPlus.DAL.Repository;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

internal static class CodingChallengeSqlChecks
{
    public static async Task RunAsync()
    {
        // Uses only a uniquely named disposable LocalDB database; never reads deployment configuration.
        var database = "CodyPlus_CodingChallenge_" + Guid.NewGuid().ToString("N");
        var connection = $@"Server=(localdb)\CodyPlusLessonChecks;Database={database};Integrated Security=True;Encrypt=False";
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(connection).Options;
        await using var setup = new ApplicationDbContext(options);
        try
        {
            await setup.Database.EnsureCreatedAsync();
            setup.Users.Add(new ApplicationUser { Id = "race", UserName = "race" });
            for (var stageOrder = 1; stageOrder <= 5; stageOrder++)
            {
                var stage = new Stage { Order = stageOrder };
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
            var stageOne = catalog.Single(stage => stage.Order == 1);
            var challenge = stageOne.Activities.Single(activity => activity.Type == ActivityType.CodingChallenge);
            setup.CodingChallenges.Add(new CodingChallenge
            {
                ActivityId = challenge.Id, Topic = "Loops", ProblemStatement = "Compute a sum.",
                TestCases =
                [
                    new CodingChallengeTestCase { Order = 1, Input = "one", ExpectedOutput = "out:one" },
                    new CodingChallengeTestCase { Order = 2, Input = "two", ExpectedOutput = "out:two", IsHidden = true }
                ]
            });
            foreach (var prerequisite in stageOne.Activities.Where(activity => activity.Order < challenge.Order))
            {
                setup.UserActivityProgresses.Add(new UserActivityProgress { UserId = "race", ActivityId = prerequisite.Id });
            }
            await setup.SaveChangesAsync();

            var gate = new EvaluationGate();
            var results = await Task.WhenAll(CompleteAsync(options, challenge.Id, gate), CompleteAsync(options, challenge.Id, gate));
            Check(results.Count(result => result == CodingChallengeActionStatus.Completed) == 1
                && results.Count(result => result == CodingChallengeActionStatus.AlreadyCompleted) == 1,
                "concurrent passing evaluations return one Completed and one AlreadyCompleted");
            Check(await setup.UserActivityProgresses.CountAsync(progress =>
                progress.UserId == "race" && progress.ActivityId == challenge.Id) == 1,
                "unique SQL user/activity index stores one completion record");
            var progress = await new StudentProgressService(new StageRepository(setup),
                new UserActivityProgressRepository(setup)).GetProgressAsync("race");
            Check(progress.TotalXp == 70 && progress.CompletedActivitiesCount == 4,
                "concurrent evaluation derives exactly one 25 XP reward");
        }
        finally
        {
            await setup.Database.EnsureDeletedAsync();
        }
        Console.WriteLine("Coding Challenge SQL concurrency checks passed using a temporary LocalDB database.");
    }

    private static async Task<CodingChallengeActionStatus> CompleteAsync(DbContextOptions<ApplicationDbContext> options,
        int activityId, EvaluationGate gate)
    {
        await using var db = new ApplicationDbContext(options);
        var progressService = new StudentProgressService(new StageRepository(db), new UserActivityProgressRepository(db));
        var service = new CodingChallengeService(new CodingChallengeRepository(db), new CodingChallengeHintRepository(db), progressService,
            new GateJudge0Client(gate), new NoOpGeminiClient(), Options.Create(new Judge0Options()));
        var result = await service.EvaluateAsync("race", activityId,
            new EvaluateCodingChallengeRequest { SourceCode = "valid" }, default);
        return result.Status;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception("FAIL Coding Challenge SQL: " + message);
        }
        Console.WriteLine("PASS Coding Challenge SQL: " + message);
    }

    private sealed class EvaluationGate
    {
        private readonly TaskCompletionSource _bothAtLastCase = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _lastCaseArrivals;

        public async Task WaitAsync(CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _lastCaseArrivals) == 2)
            {
                _bothAtLastCase.TrySetResult();
            }
            await _bothAtLastCase.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);
        }
    }

    private sealed class GateJudge0Client(EvaluationGate gate) : IJudge0Client
    {
        public async Task<Judge0ExecutionResult> ExecuteAsync(string sourceCode, string? stdin,
            CancellationToken cancellationToken)
        {
            if (stdin == "two")
            {
                await gate.WaitAsync(cancellationToken);
            }
            return new Judge0ExecutionResult(Judge0ExecutionStatus.Accepted, "out:" + stdin);
        }
    }

    private sealed class NoOpGeminiClient : IGeminiHintClient
    {
        public Task<string> GetHintAsync(string topic, string problemStatement, string sourceCode, int hintNumber,
            IReadOnlyList<string> previousHints, CancellationToken cancellationToken) => Task.FromResult("hint");
    }
}
