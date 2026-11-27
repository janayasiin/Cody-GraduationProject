using System.Text.Json;
using CodyPlus.BLL.Services.CodingChallenges;
using CodyPlus.BLL.Services.StudentProgress;
using CodyPlus.DAL.Data;
using CodyPlus.DAL.DTOs.CodingChallenges;
using CodyPlus.DAL.Models;
using CodyPlus.DAL.Repository;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

internal static partial class CodingChallengeChecks
{
    private static async Task CheckStage1ExpectedOutputAsync()
    {
        using var content = JsonDocument.Parse(await File.ReadAllTextAsync(
            Path.Combine(FindProjectRoot(), "content", "stage1-coding-challenge.json")));
        var reviewed = content.RootElement[0];
        var expectedOutput = reviewed.GetProperty("testCases")[0].GetProperty("expectedOutput").GetString()!;
        Check(expectedOutput == "Hello CodyPlus!", "Stage 1 reviewed content has the exact required output");
        (string Name, string Body, string Output, Judge0ExecutionStatus Execution, bool Pass)[] cases =
        [
            ("exact output", "cout << \"Hello CodyPlus!\";", "Hello CodyPlus!", Judge0ExecutionStatus.Accepted, true),
            ("final newline", "cout << \"Hello CodyPlus!\" << endl;", "Hello CodyPlus!\n", Judge0ExecutionStatus.Accepted, true),
            ("missing punctuation", "cout << \"Hello CodyPlus\";", "Hello CodyPlus", Judge0ExecutionStatus.Accepted, false),
            ("wrong case", "cout << \"hello CodyPlus!\";", "hello CodyPlus!", Judge0ExecutionStatus.Accepted, false),
            ("arbitrary text", "cout << \"Anything\";", "Anything", Judge0ExecutionStatus.Accepted, false),
            ("number", "cout << 123;", "123", Judge0ExecutionStatus.Accepted, false),
            ("empty output", "", "", Judge0ExecutionStatus.Accepted, false),
            ("additional text", "cout << \"Hello CodyPlus! extra\";", "Hello CodyPlus! extra", Judge0ExecutionStatus.Accepted, false),
            ("compilation failure", "cout << \"Hello CodyPlus!\"", "", Judge0ExecutionStatus.CompilationError, false)
        ];
        foreach (var test in cases)
        {
            await using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseSqlite(connection).Options);
            await db.Database.EnsureCreatedAsync();
            db.Users.Add(new ApplicationUser { Id = "stage1-test", UserName = "stage1-test" });
            var rewards = new[] { 10, 15, 20, 25, 30 };
            for (var order = 1; order <= 5; order++)
                db.Stages.Add(new Stage { Order = order, Activities = Enumerable.Range(1, 5)
                    .Select(i => new Activity { Order = i, Type = (ActivityType)i, XpReward = rewards[i - 1] }).ToList() });
            await db.SaveChangesAsync();
            var stage = await db.Stages.Include(s => s.Activities).SingleAsync(s => s.Order == 1);
            var activity = stage.Activities.Single(a => a.Order == 4);
            foreach (var prerequisite in stage.Activities.Where(a => a.Order < 4))
                db.UserActivityProgresses.Add(new UserActivityProgress { UserId = "stage1-test",
                    ActivityId = prerequisite.Id, CompletedAt = DateTimeOffset.UtcNow });
            db.CodingChallenges.Add(new CodingChallenge { ActivityId = activity.Id,
                Topic = reviewed.GetProperty("topic").GetString()!,
                ProblemStatement = reviewed.GetProperty("problemStatement").GetString()!,
                TestCases = [new CodingChallengeTestCase { Order = 1, Input = "", ExpectedOutput = expectedOutput }] });
            await db.SaveChangesAsync();
            var progress = new StudentProgressService(new StageRepository(db), new UserActivityProgressRepository(db));
            var judge = new Stage1OutputJudge(test.Execution, test.Output);
            var service = new CodingChallengeService(new CodingChallengeRepository(db), new CodingChallengeHintRepository(db),
                progress, judge, new FakeGeminiClient(), Options.Create(new Judge0Options()));
            var source = "#include <iostream>\nusing namespace std;\nint main(){" + test.Body + " return 0;}";
            var run = await service.RunAsync("stage1-test", activity.Id, new RunCodeRequest { SourceCode = source, Stdin = "" }, default);
            Check(run.Response?.Status == test.Execution.ToString()
                && (await progress.GetProgressAsync("stage1-test")).TotalXp == 45,
                $"Stage 1 {test.Name}: Run reports execution without XP");
            var result = await service.EvaluateAsync("stage1-test", activity.Id, new EvaluateCodingChallengeRequest { SourceCode = source }, default);
            Check(result.Response?.Status == (test.Pass ? "Completed" : "Rejected"), $"Stage 1 {test.Name}: Evaluate verdict");
            var after = await progress.GetProgressAsync("stage1-test");
            Check(after.TotalXp == (test.Pass ? 70 : 45) && after.CompletedActivitiesCount == (test.Pass ? 4 : 3)
                && after.Stages.Single(s => s.Order == 1).Activities.Single(a => a.Type == ActivityType.Quiz).IsUnlocked == test.Pass
                && await db.UserActivityProgresses.CountAsync(p => p.ActivityId == activity.Id) == (test.Pass ? 1 : 0),
                $"Stage 1 {test.Name}: persisted completion, XP and Quiz access");
            if (test.Pass)
            {
                var calls = judge.Calls;
                var repeat = await service.EvaluateAsync("stage1-test", activity.Id,
                    new EvaluateCodingChallengeRequest { SourceCode = "int main(){}" }, default);
                Check(repeat.Response?.Status == "AlreadyCompleted" && judge.Calls == calls
                    && (await progress.GetProgressAsync("stage1-test")).TotalXp == 70,
                    $"Stage 1 {test.Name}: repeat awards no XP and does not regrade");
            }
        }
    }

    private sealed class Stage1OutputJudge(Judge0ExecutionStatus status, string output) : IJudge0Client
    {
        public int Calls { get; private set; }
        public Task<Judge0ExecutionResult> ExecuteAsync(string sourceCode, string? stdin, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            return Task.FromResult(new Judge0ExecutionResult(status, output));
        }
    }
}
