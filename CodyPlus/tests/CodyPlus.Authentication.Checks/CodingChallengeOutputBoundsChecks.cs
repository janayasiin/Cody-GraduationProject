using System.Net;
using System.Text;
using System.Text.Json;
using CodyPlus.BLL.Mapping;
using CodyPlus.BLL.Services.CodingChallenges;
using CodyPlus.BLL.Services.CodingChallenges.Advisory;
using CodyPlus.DAL.Data;
using CodyPlus.DAL.DTOs.CodingChallenges;
using CodyPlus.DAL.Models;
using CodyPlus.DAL.Repository;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

internal static partial class CodingChallengeChecks
{
    private static async Task CheckOutputTruncationAsync()
    {
        MapsterConfig.RegisterMappings();
        const int limit = 8000;
        var programs = new[]
        {
            "std::cout << \"Hello CodyPlus!\";",
            "int length=6,width=4,area=length*width;std::cout<<area;",
            "int points=70;if(points>=50){std::cout<<\"Gold\";}else{std::cout<<\"Bronze\";}",
            "for(int i=0;i<5;i++){std::cout<<\"Gold\"<<std::endl;}",
            "int numbers[5]={5,10,15,20,25};std::cout<<numbers[2];"
        };
        for (var stageOrder = 1; stageOrder <= 5; stageOrder++)
        {
            using var content = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(FindProjectRoot(), "content", $"stage{stageOrder}-coding-challenge.json")));
            var expected = content.RootElement[0].GetProperty("testCases")[0].GetProperty("expectedOutput").GetString()!;
            var beforeXp = ((stageOrder - 1) * 5 + 3) * 25;
            // The complete provider response fits the 64 KiB JSON cap. Only stdout is truncated.
            var cases = new (string Name, string Output, bool Pass)[]
            {
                ("hidden incorrect suffix", expected + new string(' ', limit) + "WRONG", false),
                ("valid", expected, true),
                ("incorrect", "Wrong", false),
                ("below boundary", expected.PadRight(limit - 1), true),
                ("exact boundary", expected.PadRight(limit), true),
                ("beyond boundary whitespace", expected.PadRight(limit + 1), false),
                ("incorrect at boundary", expected.PadRight(limit - 1) + "X", false),
                ("newline beyond boundary", expected.PadRight(limit) + "\n", false)
            };
            foreach (var test in cases)
            {
                await using var connection = new SqliteConnection("Data Source=:memory:");
                await connection.OpenAsync();
                await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
                    .UseSqlite(connection).Options);
                await db.Database.EnsureCreatedAsync();
                db.Users.Add(new ApplicationUser { Id = "output-test", UserName = "output-test" });
                for (var order = 1; order <= 5; order++)
                    db.Stages.Add(new Stage { Order = order, Activities = Enumerable.Range(1, 5)
                        .Select(i => new Activity { Order = i, Type = (ActivityType)i, XpReward = 25 }).ToList() });
                await db.SaveChangesAsync();
                var activities = await db.Activities.Include(a => a.Stage).ToListAsync();
                var activity = activities.Single(a => a.Stage.Order == stageOrder && a.Order == 4);
                foreach (var prerequisite in activities.Where(a => a.Stage.Order < stageOrder || (a.Stage.Order == stageOrder && a.Order < 4)))
                    db.UserActivityProgresses.Add(new UserActivityProgress { UserId = "output-test", ActivityId = prerequisite.Id });
                db.CodingChallenges.Add(new CodingChallenge { ActivityId = activity.Id, Topic = "Output",
                    ProblemStatement = "Print the greeting.", TestCases =
                    [new CodingChallengeTestCase { Order = 1, Input = "", ExpectedOutput = expected }] });
                await db.SaveChangesAsync();

                using var http = new HttpClient(new OutputBoundsHandler(test.Output)) { BaseAddress = new Uri("https://judge.invalid/") };
                var options = Options.Create(new Judge0Options { MaxOutputCharacters = limit, PollIntervalMilliseconds = 1 });
                var judge = new Judge0Client(http, options, NullLogger<Judge0Client>.Instance);
                var progress = LessonVideoTestFixtures.Progress(db);
                var service = new CodingChallengeService(new CodingChallengeRepository(db), new CodingChallengeHintRepository(db),
                    progress, judge, new FakeGeminiClient(), options, Options.Create(new CodingChallengeAdvisoryOptions
                    {
                        MandatoryEnabled = true, Stage3MandatoryEnabled = true, Stage4MandatoryEnabled = true, Stage5MandatoryEnabled = true
                    }), new Stage2CodingChallengeAdvisoryValidator());
                var source = "#include <iostream>\nint main(){" + programs[stageOrder - 1] + "return 0;}";
                var run = await service.RunAsync("output-test", activity.Id, new RunCodeRequest { SourceCode = source }, default);
                Check(run.Response?.Status == "Accepted" && run.Response.Stdout == test.Output[..Math.Min(limit, test.Output.Length)],
                    $"Stage {stageOrder} stdout {test.Name}: Run retains bounded preview and execution status");
                Check(!JsonSerializer.Serialize(run.Response).Contains("StdoutTruncated", StringComparison.OrdinalIgnoreCase),
                    "internal truncation metadata is absent from the public response");
                var result = await service.EvaluateAsync("output-test", activity.Id, new EvaluateCodingChallengeRequest { SourceCode = source }, default);
                Check(result.Response?.Status == (test.Pass ? "Completed" : "Rejected"), $"Stage {stageOrder} stdout {test.Name}: full-output grading safety");
                Check(await db.UserActivityProgresses.CountAsync(p => p.ActivityId == activity.Id) == (test.Pass ? 1 : 0),
                    $"stdout {test.Name}: completion is persisted only for an accepted evaluation");
                Check((await progress.GetProgressAsync("output-test")).TotalXp == beforeXp + (test.Pass ? 25 : 0),
                    $"stdout {test.Name}: XP is preserved");
                if (test.Pass)
                    Check((await service.EvaluateAsync("output-test", activity.Id, new() { SourceCode = source }, default)).Response?.Status == "AlreadyCompleted",
                        $"stdout {test.Name}: repeated completion remains idempotent");
            }
        }
    }

    private sealed class OutputBoundsHandler(string stdout) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new HttpResponseMessage(request.Method == HttpMethod.Post ? HttpStatusCode.Created : HttpStatusCode.OK)
            {
                Content = new StringContent(request.Method == HttpMethod.Post ? "{\"token\":\"fixture\"}" : JsonSerializer.Serialize(new
                {
                    status = new { id = 3 }, stdout = Convert.ToBase64String(Encoding.UTF8.GetBytes(stdout)),
                    stderr = (string?)null, compile_output = (string?)null
                }), Encoding.UTF8, "application/json")
            });
        }
    }
}
