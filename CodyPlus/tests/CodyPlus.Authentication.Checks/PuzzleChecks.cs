using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodyPlus.BLL.Services.Authentication;
using CodyPlus.BLL.Services.Puzzles;
using CodyPlus.BLL.Services.StudentProgress;
using CodyPlus.DAL.Data;
using CodyPlus.DAL.DTOs.Puzzles;
using CodyPlus.DAL.Models;
using CodyPlus.DAL.Repository;
using CodyPlus.PL.Controllers;
using CodyPlus.PL.Extensions;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

internal static class PuzzleChecks
{
    public static async Task RunAsync()
    {
        // New disposable database only. No appsettings, user secrets, migration application, or email.
        var database = "CodyPlus_PuzzleChecks_" + Guid.NewGuid().ToString("N");
        var connection = $@"Server=(localdb)\CodyPlusLessonChecks;Database={database};Integrated Security=True;Encrypt=False";
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(connection).Options;
        await using var setup = new ApplicationDbContext(options);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Configuration.Sources.Clear();
        var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "PuzzleChecks", ["Jwt:Audience"] = "PuzzleChecks", ["Jwt:Key"] = key
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddDbContext<ApplicationDbContext>(options => options.UseSqlServer(connection));
        builder.Services.AddRepositories();
        LessonVideoTestFixtures.Register(builder.Services);
        builder.Services.AddScoped<IStudentProgressService, StudentProgressService>();
        builder.Services.AddScoped<IPuzzleService, PuzzleService>();
        builder.Services.AddScoped<PuzzleContentImporter>();
        builder.Services.AddJwtAuthentication(builder.Configuration);
        builder.Services.AddPuzzleRateLimiting();
        builder.Services.AddControllers().AddApplicationPart(typeof(PuzzlesController).Assembly);
        await using var app = builder.Build();
        app.UseRouting();
        app.UseRateLimiter();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        try
        {
            await setup.Database.EnsureCreatedAsync();
            setup.Users.AddRange(new ApplicationUser { Id = "a", UserName = "a" },
                new ApplicationUser { Id = "b", UserName = "b" }, new ApplicationUser { Id = "race", UserName = "race" },
                new ApplicationUser { Id = "cancel", UserName = "cancel" });
            for (var order = 1; order <= 5; order++)
            {
                var stage = new Stage { Order = order };
                // Insert in reverse order so IDs cannot stand in for ordering or stage identity.
                for (var activityOrder = 5; activityOrder >= 1; activityOrder--)
                {
                    stage.Activities.Add(new Activity { Order = activityOrder, Type = (ActivityType)activityOrder,
                        XpReward = new[] { 10, 15, 20, 25, 30 }[activityOrder - 1] });
                }
                setup.Stages.Add(stage);
            }
            await setup.SaveChangesAsync();
            var stages = await new StageRepository(setup).GetWithActivitiesAsync();
            var activity = stages[0].Activities.Single(activity => activity.Type == ActivityType.Puzzle);
            var lesson = stages[0].Activities.Single(activity => activity.Type == ActivityType.Lesson);
            var sourcePath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../content/puzzles.json"));
            var source = JsonNode.Parse(await File.ReadAllTextAsync(sourcePath))!.AsArray();
            // Test-only duplicate of supplied content exercises a multi-question set. Not shipped as content.
            var secondFixture = source[0]!.DeepClone();
            secondFixture["id"] = 2;
            async Task Import(JsonArray data)
            {
                await using var scope = app.Services.CreateAsyncScope();
                await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(data.ToJsonString()));
                await scope.ServiceProvider.GetRequiredService<PuzzleContentImporter>().ImportAsync(stream, default);
            }
            await Import(source);
            var original = (await new PuzzleRepository(setup).GetQuestionsAsync(activity.Id, default)).Single();
            var originalBlocks = original.Blocks.OrderBy(block => block.CorrectOrder)
                .Select(block => (block.Id, block.SourceId, block.Code, block.CorrectOrder)).ToArray();
            source.Add(secondFixture);
            await Import(source);
            var questions = await new PuzzleRepository(setup).GetQuestionsAsync(activity.Id, default);
            Check(questions.Count == 2 && questions[0].Id == original.Id && questions[0].SourceId == original.SourceId
                && questions[0].Title == original.Title && questions[0].Order == original.Order
                && questions[0].Blocks.OrderBy(block => block.CorrectOrder)
                    .Select(block => (block.Id, block.SourceId, block.Code, block.CorrectOrder)).SequenceEqual(originalBlocks)
                && questions[1].Order == 2, "safe append preserves existing question/block IDs, content, answers and order");
            var idsBefore = questions.SelectMany(question => question.Blocks).Select(block => block.Id).Order().ToArray();
            await Import(source);
            Check((await new PuzzleRepository(setup).GetQuestionsAsync(activity.Id, default))
                .SelectMany(question => question.Blocks).Select(block => block.Id).Order().SequenceEqual(idsBefore), "import idempotent, opaque IDs preserved");
            var conflict = (JsonArray)source.DeepClone();
            conflict[0]!["title"] = "conflict";
            await RejectImport(conflict);
            var editedCode = (JsonArray)source.DeepClone();
            editedCode[0]!["blocks"]![0]!["code"] = "changed";
            await RejectImport(editedCode);
            var editedAnswer = (JsonArray)source.DeepClone();
            editedAnswer[0]!["correctOrder"] = new JsonArray("5", "2", "4", "3", "6", "1");
            await RejectImport(editedAnswer);
            await RejectImport(new JsonArray(source[1]!.DeepClone(), source[0]!.DeepClone()));
            await RejectImport(new JsonArray(source[0]!.DeepClone()));
            var replaced = (JsonArray)source.DeepClone();
            replaced[0]!["id"] = "replacement";
            await RejectImport(replaced);
            var caseCollision = (JsonArray)source.DeepClone();
            caseCollision[0]!["id"] = "a";
            caseCollision[1]!["id"] = "A";
            await RejectImport(caseCollision);
            foreach (var invalidId in new[] { "1 ", "é", "Block" })
            {
                var invalidIds = (JsonArray)source.DeepClone();
                invalidIds[0]!["blocks"]![0]!["id"] = invalidId;
                await RejectImport(invalidIds);
            }
            var malformed = (JsonArray)source.DeepClone();
            malformed[0]!["correctOrder"] = new JsonArray("1", "1");
            await RejectImport(malformed);
            var unsupported = (JsonArray)source.DeepClone();
            unsupported[0]!["stage"] = "unconfirmed-slug";
            await RejectImport(unsupported);
            async Task RejectImport(JsonArray data)
            {
                try { await Import(data); throw new Exception("Expected import rejection"); }
                catch (InvalidOperationException) { Check(true, "conflicting/malformed/unmapped import rejected"); }
            }
            async Task<T> InScope<T>(Func<IServiceProvider, Task<T>> action)
            {
                await using var scope = app.Services.CreateAsyncScope();
                return await action(scope.ServiceProvider);
            }
            async Task<PuzzleResult<PuzzleSubmissionResponse>> Submit(string user, PuzzleQuestion question, List<Guid>? order = null)
            {
                return await InScope(sp => sp.GetRequiredService<IPuzzleService>().SubmitAsync(user, activity.Id, question.Id,
                    new SubmitPuzzleRequest { OrderedBlockIds = order ?? Answer(question) }, default));
            }
            Check((await Submit("a", questions[0])).Status == PuzzleStatus.Locked, "locked submission rejected");
            foreach (var user in new[] { "a", "race", "cancel" })
            {
                await InScope(async sp => { await LessonVideoTestFixtures.CoverageAsync(sp.GetRequiredService<ApplicationDbContext>(), user, lesson.Id); return true; });
                Check(await InScope(sp => sp.GetRequiredService<IStudentProgressService>().CompleteLessonAsync(user, lesson.Id))
                    == LessonCompletionStatus.Completed, "existing Lesson behavior preserved");
            }
            Check((await Submit("a", questions[0], Answer(questions[0]).AsEnumerable().Reverse().ToList())).Response!.Status == "Incorrect", "wrong answer not stored");
            Check((await Submit("a", questions[0], Enumerable.Repeat(questions[0].Blocks.First().Id, 6).ToList())).Status == PuzzleStatus.InvalidBlocks, "duplicate blocks rejected");
            Check((await Submit("a", questions[0], Answer(questions[1]))).Status == PuzzleStatus.InvalidBlocks, "foreign blocks rejected");
            Check((await Submit("a", questions[0], Answer(questions[0]).Take(5).ToList())).Status == PuzzleStatus.InvalidBlocks, "missing blocks rejected");
            Check((await Submit("a", questions[0])).Response!.Status == "Correct", "first question does not complete activity");
            var appendedAfterProgress = (JsonArray)source.DeepClone();
            var thirdFixture = source[0]!.DeepClone();
            thirdFixture["id"] = 3;
            appendedAfterProgress.Add(thirdFixture);
            await RejectImport(appendedAfterProgress);
            await Import(source);
            Check(await setup.PuzzleQuestions.CountAsync(question => question.ActivityId == activity.Id) == 2
                && !await setup.UserActivityProgresses.AnyAsync(row => row.UserId == "a" && row.ActivityId == activity.Id),
                "one solved question alone blocks append; identical reimport still succeeds");

            var unusedActivity = stages[2].Activities.Single(item => item.Type == ActivityType.Puzzle);
            var unusedSource = new JsonArray(source[0]!.DeepClone());
            unusedSource[0]!["stage"] = 3;
            unusedSource[0]!["id"] = "question-a_1";
            await Import(unusedSource);
            setup.UserActivityProgresses.Add(new UserActivityProgress { UserId = "b", ActivityId = unusedActivity.Id });
            await setup.SaveChangesAsync();
            var completedAppend = (JsonArray)unusedSource.DeepClone();
            var extra = unusedSource[0]!.DeepClone();
            extra["id"] = "question-b_2";
            completedAppend.Add(extra);
            await RejectImport(completedAppend);
            await Import(unusedSource);
            Check(!await setup.UserPuzzleQuestionProgresses.AnyAsync(row => row.PuzzleQuestion.ActivityId == unusedActivity.Id)
                && await setup.PuzzleQuestions.CountAsync(question => question.ActivityId == unusedActivity.Id) == 1,
                "activity completion alone blocks append; canonical lowercase IDs and identical import accepted");

            var newStageQuestion = source[0]!.DeepClone();
            newStageQuestion["stage"] = 4;
            var rejectedBatch = new JsonArray(newStageQuestion);
            foreach (var question in appendedAfterProgress) { rejectedBatch.Add(question!.DeepClone()); }
            await RejectImport(rejectedBatch);
            var fourthActivity = stages[3].Activities.Single(item => item.Type == ActivityType.Puzzle);
            Check(!await setup.PuzzleQuestions.AnyAsync(question => question.ActivityId == fourthActivity.Id),
                "rejected multi-activity import persists no earlier additions");
            Check((await Submit("a", questions[0])).Response!.Status == "AlreadySolved", "solved question idempotent");
            var partial = await InScope(sp => sp.GetRequiredService<IStudentProgressService>().GetProgressAsync("a"));
            Check(partial.TotalXp == 10 && !partial.Stages[0].Activities[2].IsUnlocked, "partial puzzle grants no XP and no unlocking");

            await app.StartAsync();
            using var http = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
            var route = $"/api/activities/{activity.Id}/puzzle";
            Check((await http.GetAsync(route)).StatusCode == HttpStatusCode.NotFound, "legacy question GET removed 404");
            Check((await http.PostAsJsonAsync(route + $"/questions/{questions[0].Id}/submit", new { orderedBlockIds = Answer(questions[0]) })).StatusCode == HttpStatusCode.NotFound, "legacy question POST removed 404");
            Check((await Submit("a", questions[1])).Response!.Status == "ActivityCompleted", "retained legacy service remains compatible with stored data");
            Check((await Submit("a", questions[1])).Response!.Status == "AlreadyCompleted", "completion replay idempotent");
            var progress = await InScope(sp => sp.GetRequiredService<IStudentProgressService>().GetProgressAsync("a"));
            Check(progress.TotalXp == 25 && progress.CompletedActivitiesCount == 2 && progress.Stages[0].Activities[2].IsUnlocked, "Puzzle adds exactly 15 XP and unlocks Game");
            Check(await setup.UserPuzzleQuestionProgresses.CountAsync(row => row.UserId == "b") == 0, "no cross-user writes");

            // Actual independent SQL Server connections: identical and different final-question races.
            var race = await Task.WhenAll(Submit("race", questions[0]), Submit("race", questions[0]), Submit("race", questions[1]));
            Check(race.All(result => result.Status == PuzzleStatus.Success)
                && await setup.UserPuzzleQuestionProgresses.CountAsync(row => row.UserId == "race") == 2
                && await setup.UserActivityProgresses.CountAsync(row => row.UserId == "race" && row.ActivityId == activity.Id) == 1,
                "concurrent submissions persist two solutions and exactly one activity completion");
            Check((await InScope(sp => sp.GetRequiredService<IStudentProgressService>().GetProgressAsync("race"))).TotalXp == 25, "race cannot duplicate XP");
            await using (var rollback = new ApplicationDbContext(options))
            {
                var repository = new PuzzleRepository(rollback);
                try
                {
                    await repository.WithSubmissionLockAsync<int>("cancel", activity.Id, async token =>
                    {
                        await repository.AddSolutionAsync("cancel", questions[0].Id, token);
                        throw new OperationCanceledException();
                    }, default);
                }
                catch (OperationCanceledException) { }
                Check(!rollback.ChangeTracker.Entries().Any()
                    && !await setup.UserPuzzleQuestionProgresses.AnyAsync(row => row.UserId == "cancel"), "failed/cancelled operation rolls back and clears tracking");
            }
            // Missing content never auto-completes: establish prerequisites in this isolated fixture only.
            foreach (var item in stages[0].Activities.Where(item => item.Order > 2))
            {
                setup.UserActivityProgresses.Add(new UserActivityProgress { UserId = "a", ActivityId = item.Id });
            }
            setup.UserActivityProgresses.Add(new UserActivityProgress { UserId = "a", ActivityId = stages[1].Activities.Single(item => item.Type == ActivityType.Lesson).Id });
            await setup.SaveChangesAsync();
            var empty = stages[1].Activities.Single(item => item.Type == ActivityType.Puzzle);
            Check((await http.GetAsync($"/api/activities/{empty.Id}/puzzle")).StatusCode == HttpStatusCode.NotFound, "legacy content route remains disabled");
            Check((await InScope(sp => sp.GetRequiredService<IPuzzleService>().SubmitAsync("a", empty.Id, 1,
                new SubmitPuzzleRequest { OrderedBlockIds = Answer(questions[0]) }, default))).Status == PuzzleStatus.NotConfigured, "empty puzzle cannot complete");
            Check(await setup.Stages.CountAsync() == 5 && await setup.Activities.CountAsync() == 25, "five stages and 25 activities unchanged");
            Console.WriteLine("Puzzle SQL/API checks passed; only a disposable test database was used.");
        }
        finally
        {
            await app.StopAsync();
            await setup.Database.EnsureDeletedAsync();
        }
    }

    private static List<Guid> Answer(PuzzleQuestion question) => question.Blocks.OrderBy(block => block.CorrectOrder).Select(block => block.Id).ToList();
    private static void Check(bool value, string label)
    {
        if (!value) { throw new Exception("FAIL Puzzle: " + label); }
        Console.WriteLine("PASS Puzzle: " + label);
    }
}
