using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CodyPlus.BLL.Mapping;
using CodyPlus.BLL.Services.Authentication;
using CodyPlus.BLL.Services.Lessons;
using CodyPlus.BLL.Services.StudentProgress;
using CodyPlus.DAL.Data;
using CodyPlus.DAL.DTOs.Lessons;
using CodyPlus.DAL.Models;
using CodyPlus.DAL.Repository;
using CodyPlus.DAL.SeedData;
using CodyPlus.PL.Controllers;
using CodyPlus.PL.Extensions;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Options;

internal static class LessonVideoProgressChecks
{
    private static int checks;
    private const string Previous = "20261119120000_AddAdminStudentManagement";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static void RunOffline()
    {
        DirectoryInfo? directory = new(Environment.CurrentDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "CodyPlus.PL", "appsettings.json"))) directory = directory.Parent;
        if (directory is null) throw new InvalidOperationException("Run from the CodyPlus repository.");
        var config = new ConfigurationBuilder().AddJsonFile(Path.Combine(directory.FullName, "CodyPlus.PL", "appsettings.json")).Build();
        var actual = config.GetSection("LessonVideos").Get<LessonVideoOptions>()!;
        foreach (var (stage, expected) in LessonVideoTestFixtures.Videos().Stages)
            Check(actual.TryGet(stage, out var video) && video.YouTubeVideoId == expected.YouTubeVideoId
                && video.DurationSeconds == expected.DurationSeconds, "authoritative video metadata stage " + stage);
        Check(!new LessonVideoOptions().TryGet(1, out _), "missing configuration fails closed");
        Check(!new LessonVideoOptions { Stages = new() { [1] = new() { YouTubeVideoId = "7gjpcyBICwM", DurationSeconds = 0 } } }.TryGet(1, out _), "zero duration fails closed");
        List<LessonVideoRange> input = [new(100, 120), new(0, 30), new(30, 60), new(40, 80), new(0, 30)];
        var merged = LessonVideoRanges.Merge(input);
        Check(merged.SequenceEqual(new[] { new LessonVideoRange(0, 80), new LessonVideoRange(100, 120) }), "overlap adjacency duplicates order and skipped gap");
        Check(LessonVideoRanges.Watched(merged) == 100, "only union lengths count");
        Check(LessonVideoRanges.Merge(merged.Concat(input)).SequenceEqual(merged), "rewatching and retry are idempotent");
        foreach (var duration in new[] { 137m, 172m, 216m, 238m, 191m })
        {
            Check(!LessonVideoRanges.MeetsRequirement(duration * .9m - .000001m, duration), "below exact threshold " + duration);
            Check(LessonVideoRanges.MeetsRequirement(duration * .9m, duration), "exact threshold " + duration);
            Check(LessonVideoRanges.MeetsRequirement(duration, duration), "full coverage " + duration);
        }
        foreach (var range in new[] { new LessonVideoRange(-1, 10), new(10, 10), new(20, 10), new(0, 138) })
            Check(!LessonVideoRanges.Valid([range], 137), "invalid interval " + range);
        Check(LessonVideoRanges.Read(LessonVideoRanges.Write(merged), 137).SequenceEqual(merged), "decimal storage roundtrip");
        var rejected = false;
        try { LessonVideoRanges.Read("not json", 137); } catch (InvalidOperationException) { rejected = true; }
        Check(rejected, "corrupt stored coverage is not silently trusted");
        Console.WriteLine($"LESSON VIDEO OFFLINE PASSED: {checks} assertions");
    }

    public static async Task RunSqlAsync()
    {
        RunOffline();
        const string localMaster = "Server=(localdb)\\MSSQLLocalDB;Database=master;Integrated Security=True;Encrypt=True;TrustServerCertificate=True;Connect Timeout=10";
        var name = "CodyPlus_LessonVideo_" + Guid.NewGuid().ToString("N");
        var created = false;
        await using var master = new SqlConnection(localMaster);
        try
        {
            await master.OpenAsync();
            await using var command = master.CreateCommand();
            command.CommandText = "SELECT DB_NAME(), CONVERT(int, SERVERPROPERTY('IsLocalDB')), CONVERT(nvarchar(128),SERVERPROPERTY('MachineName'))";
            await using (var reader = await command.ExecuteReaderAsync())
                Check(await reader.ReadAsync() && reader.GetString(0) == "master" && reader.GetInt32(1) == 1
                    && reader.GetString(2).Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase), "local server identity before any writes");
            command.CommandText = "SELECT COUNT(*) FROM sys.databases WHERE name=@name";
            command.Parameters.AddWithValue("@name", name);
            Check(Convert.ToInt32(await command.ExecuteScalarAsync()) == 0, "new disposable database only");
            command.Parameters.Clear(); command.CommandText = $"CREATE DATABASE [{name}]";
            await command.ExecuteNonQueryAsync(); created = true;
            var connection = new SqlConnectionStringBuilder(localMaster) { InitialCatalog = name }.ConnectionString;
            var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(connection).Options;
            await using (var db = new ApplicationDbContext(options))
            {
                await db.GetService<IMigrator>().MigrateAsync(Previous);
                await StageSeedData.SeedAsync(db); await ActivitySeedData.SeedAsync(db);
                db.Users.AddRange(new[] { "student", "other", "legacy", "race", "conflict", "mismatch", "deactivated" }
                    .Concat(Enumerable.Range(1, 5).Select(i => "stage" + i)).Select(id => new ApplicationUser
                    { Id = id, UserName = id, Email = id + "@example.invalid", EmailConfirmed = true, FullName = "Fixture " + id,
                        SecurityStamp = Guid.NewGuid().ToString("N"), IsDeactivated = id == "deactivated" }));
                await db.SaveChangesAsync();
                var first = await db.Activities.OrderBy(a => a.Stage.Order).ThenBy(a => a.Order).FirstAsync();
                db.UserActivityProgresses.Add(new() { UserId = "legacy", ActivityId = first.Id });
                await db.SaveChangesAsync();
                var users = await db.Users.AsNoTracking().OrderBy(u => u.Id).Select(u => new { u.Id, u.FullName, u.SecurityStamp }).ToListAsync();
                var completion = await db.UserActivityProgresses.AsNoTracking().SingleAsync();
                await db.Database.MigrateAsync();
                Check((await db.Database.GetAppliedMigrationsAsync()).Count() == 14, "exact additive migration chain applied locally");
                Check(JsonSerializer.Serialize(users) == JsonSerializer.Serialize(await db.Users.AsNoTracking().OrderBy(u => u.Id)
                    .Select(u => new { u.Id, u.FullName, u.SecurityStamp }).ToListAsync()), "migration preserves accounts and stamps");
                Check(await db.UserActivityProgresses.CountAsync() == 1 && (await db.UserActivityProgresses.AsNoTracking().SingleAsync()).CompletedAt == completion.CompletedAt
                    && await db.Activities.CountAsync() == 25 && await db.UserLessonVideoProgresses.CountAsync() == 0,
                    "migration preserves catalog and historical completion without fabricated coverage");
                await db.Database.MigrateAsync();
                Check((await db.Database.GetAppliedMigrationsAsync()).Count() == 14, "migration repeat is idempotent");
            }
            MapsterConfig.RegisterMappings();
            List<Stage> catalog;
            await using (var db = new ApplicationDbContext(options)) catalog = await new StageRepository(db).GetWithActivitiesAsync();
            var lesson = catalog[0].Activities.Single(a => a.Type == ActivityType.Lesson).Id;
            var puzzle = catalog[0].Activities.Single(a => a.Type == ActivityType.Puzzle).Id;
            LessonVideoProgressService Video(ApplicationDbContext db, LessonVideoOptions? videos = null) => new(
                LessonVideoTestFixtures.Progress(db), new LessonVideoProgressRepository(db), Options.Create(videos ?? LessonVideoTestFixtures.Videos()));
            async Task<LessonVideoResult> Save(string user, params LessonVideoRange[] ranges)
            {
                await using var db = new ApplicationDbContext(options);
                return await Video(db).SaveAsync(user, lesson, Request("7gjpcyBICwM", ranges));
            }
            await using (var db = new ApplicationDbContext(options))
            {
                var zero = (await Video(db).GetAsync("student", lesson)).Response!;
                Check(zero.WatchedSeconds == 0 && !zero.CanComplete && !zero.IsCompleted, "initial zero coverage");
                Check((await Video(db).GetAsync("student", int.MaxValue)).Status == LessonVideoStatus.ActivityNotFound, "missing activity");
                Check((await Video(db).GetAsync("student", puzzle)).Status == LessonVideoStatus.NotLesson, "wrong activity type");
                Check((await Video(db).GetAsync("student", catalog[1].Activities.First().Id)).Status == LessonVideoStatus.Locked, "later lesson locked");
                Check((await Video(db, new()).GetAsync("student", lesson)).Status == LessonVideoStatus.VideoNotConfigured, "missing metadata 503 status");
                Check(await LessonVideoTestFixtures.Progress(db).CompleteLessonAsync("legacy", lesson) == LessonCompletionStatus.AlreadyCompleted,
                    "historical completion before watch requirement");
                var legacy = (await Video(db).GetAsync("legacy", lesson)).Response!;
                Check(legacy.IsCompleted && legacy.CanComplete && legacy.WatchedSeconds == 0, "legacy eligibility without fabricated coverage");
                var noConfig = new StudentProgressService(new StageRepository(db), new UserActivityProgressRepository(db), new LessonVideoProgressRepository(db), Options.Create(new LessonVideoOptions()));
                Check(await noConfig.CompleteLessonAsync("legacy", lesson) == LessonCompletionStatus.AlreadyCompleted, "legacy completion even without configuration");
                Check(await noConfig.CompleteLessonAsync("student", lesson) == LessonCompletionStatus.VideoNotConfigured, "new completion fails closed without config");
                Check((await Video(db).SaveAsync("student", lesson, Request("abcdefghijk", [new(0, 10)]))).Status == LessonVideoStatus.VideoMismatch,
                    "request video mismatch");
            }
            Check((await Save("student", new(0, 30), new(70, 90))).Response!.WatchedSeconds == 50, "example unique coverage with skipped gap");
            Check((await Save("student", new(0, 120), new(-1, 10))).Status == LessonVideoStatus.InvalidRanges, "invalid batch rejected atomically");
            await using (var db = new ApplicationDbContext(options))
            {
                Check((await Video(db).GetAsync("student", lesson)).Response!.WatchedSeconds == 50, "invalid batch leaves stored coverage unchanged");
                Check((await Video(db).GetAsync("other", lesson)).Response!.WatchedSeconds == 0, "student coverage isolation");
                var progress = await LessonVideoTestFixtures.Progress(db).GetProgressAsync("student");
                Check(progress.TotalXp == 0 && progress.CompletedActivitiesCount == 0 && !progress.Stages[0].Activities[1].IsUnlocked
                    && await db.UserAchievements.CountAsync() == 0, "watch save gives no XP completion unlock or achievement");
            }
            Check((await Save("student", new(90, 100), new(20, 80), new(0, 30))).Response!.WatchedSeconds == 100, "persisted overlap adjacency duplicate and order union");
            Check(!(await Save("student", new LessonVideoRange(100, 123.299m))).Response!.CanComplete, "just below 90 percent blocked");
            await using (var db = new ApplicationDbContext(options))
                Check(await LessonVideoTestFixtures.Progress(db).CompleteLessonAsync("student", lesson) == LessonCompletionStatus.WatchRequirementNotMet, "existing completion enforces threshold");
            Check((await Save("student", new LessonVideoRange(123.299m, 123.3m))).Response!.CanComplete, "exact decimal 90 percent eligible");
            await using (var db = new ApplicationDbContext(options))
            {
                Check(await LessonVideoTestFixtures.Progress(db).CompleteLessonAsync("student", lesson) == LessonCompletionStatus.Completed, "watched lesson completes normally");
                Check(await LessonVideoTestFixtures.Progress(db).CompleteLessonAsync("student", lesson) == LessonCompletionStatus.AlreadyCompleted, "repeat completion unchanged");
                var progress = await LessonVideoTestFixtures.Progress(db).GetProgressAsync("student");
                Check(progress.TotalXp == 10 && progress.CompletedActivitiesCount == 1 && progress.Stages[0].Activities[1].IsUnlocked, "configured XP once and next activity unlocked");
                Check((await Video(db).SaveAsync("legacy", lesson, Request("7gjpcyBICwM", [new(0, 137)]))).Response!.WatchedSeconds == 0
                    && !await db.UserLessonVideoProgresses.AnyAsync(p => p.UserId == "legacy"), "legacy POST does not manufacture coverage");
                db.UserLessonVideoProgresses.Add(new() { UserId = "mismatch", ActivityId = lesson, YouTubeVideoId = "abcdefghijk", WatchedRangesJson = "[]" });
                await db.SaveChangesAsync();
                Check(await LessonVideoTestFixtures.Progress(db).CompleteLessonAsync("mismatch", lesson) == LessonCompletionStatus.VideoMismatch, "stored video mismatch blocks completion");
            }
            foreach (var stage in catalog)
            {
                var user = "stage" + stage.Order;
                var target = stage.Activities.Single(a => a.Type == ActivityType.Lesson);
                var video = LessonVideoTestFixtures.Videos().Stages[stage.Order];
                await using var db = new ApplicationDbContext(options);
                var earlier = catalog.Where(s => s.Order < stage.Order).SelectMany(s => s.Activities);
                db.UserActivityProgresses.AddRange(earlier.Select(a => new UserActivityProgress { UserId = user, ActivityId = a.Id }));
                await db.SaveChangesAsync();
                var saved = await Video(db).SaveAsync(user, target.Id, Request(video.YouTubeVideoId, [new(0, video.DurationSeconds)]));
                Check(saved.Response is { CanComplete: true, WatchedPercentage: 100 } && saved.Response.StageId == stage.Id,
                    $"stage {stage.Order} resolved through catalog activity {target.Id} and full coverage");
                Check(await LessonVideoTestFixtures.Progress(db).CompleteLessonAsync(user, target.Id) == LessonCompletionStatus.Completed, "completion for mapped stage " + stage.Order);
                Console.WriteLine($"SEED_MAPPING StageOrder={stage.Order} StageId={stage.Id} ActivityId={target.Id} Type={(int)target.Type} Order={target.Order} XP={target.XpReward}");
            }
            await Pair(new(0, 30), new(70, 90), 50, "concurrent initial inserts");
            await Pair(new(30, 50), new(90, 100), 80, "concurrent rowversion updates");
            async Task Pair(LessonVideoRange a, LessonVideoRange b, decimal expected, string label)
            {
                var gate = new SaveGate(false);
                var raceOptions = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(connection).AddInterceptors(gate).Options;
                await using var first = new ApplicationDbContext(raceOptions); await using var second = new ApplicationDbContext(raceOptions);
                var results = await Task.WhenAll(new LessonVideoProgressRepository(first).MergeAsync("race", lesson, "7gjpcyBICwM", 137, [a]),
                    new LessonVideoProgressRepository(second).MergeAsync("race", lesson, "7gjpcyBICwM", 137, [b]));
                Check(results.All(r => r.Status == LessonVideoSaveStatus.Success), label + " both requests succeed after coordination retry");
                await using var read = new ApplicationDbContext(options);
                var row = await read.UserLessonVideoProgresses.AsNoTracking().SingleAsync(p => p.UserId == "race" && p.ActivityId == lesson);
                Check(row.RowVersion.Length == 8 && LessonVideoRanges.Watched(LessonVideoRanges.Read(row.WatchedRangesJson, 137)) == expected,
                    label + " union preserved in one row with native SQL rowversion");
            }
            var conflictOptions = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(connection)
                .AddInterceptors(new ForceVersionConflict()).Options;
            await using (var db = new ApplicationDbContext(options))
            {
                db.UserLessonVideoProgresses.Add(new() { UserId = "conflict", ActivityId = lesson,
                    YouTubeVideoId = "7gjpcyBICwM", WatchedRangesJson = LessonVideoRanges.Write([new(0, 10)]) });
                await db.SaveChangesAsync();
            }
            await using (var db = new ApplicationDbContext(conflictOptions))
            {
                var conflict = await new LessonVideoProgressRepository(db).MergeAsync("conflict", lesson, "7gjpcyBICwM", 137, [new(20, 30)]);
                Check(conflict.Status == LessonVideoSaveStatus.ConcurrencyConflict, "retry budget exhausted returns explicit conflict");
                Check(!db.ChangeTracker.Entries<UserLessonVideoProgress>().Any(), "conflict detaches stale watch rows");
            }
            await using (var db = new ApplicationDbContext(options))
                Check(LessonVideoRanges.Watched(LessonVideoRanges.Read((await new LessonVideoProgressRepository(db).GetAsync("conflict", lesson))!.WatchedRangesJson, 137)) == 10,
                    "exhausted retries do not replace or inflate stored ranges");
            await Save("race", new LessonVideoRange(0, 137));
            var completeGate = new SaveGate(true);
            var completionOptions = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(connection).AddInterceptors(completeGate).Options;
            await using (var a = new ApplicationDbContext(completionOptions)) await using (var b = new ApplicationDbContext(completionOptions))
            {
                var results = await Task.WhenAll(LessonVideoTestFixtures.Progress(a).CompleteLessonAsync("race", lesson), LessonVideoTestFixtures.Progress(b).CompleteLessonAsync("race", lesson));
                Check(results.Count(x => x == LessonCompletionStatus.Completed) == 1 && results.Count(x => x == LessonCompletionStatus.AlreadyCompleted) == 1,
                    "overlapping SQL completion one created one AlreadyCompleted");
            }
            await using (var db = new ApplicationDbContext(options))
            {
                Check((await LessonVideoTestFixtures.Progress(db).GetProgressAsync("race")).TotalXp == 10, "concurrent completion exactly one XP award");
                using var canceled = new CancellationTokenSource(); canceled.Cancel();
                var stopped = false;
                try { await new LessonVideoProgressRepository(db).MergeAsync("other", lesson, "7gjpcyBICwM", 137, [new(0, 10)], canceled.Token); }
                catch (OperationCanceledException) { stopped = true; }
                Check(stopped && !await db.UserLessonVideoProgresses.AnyAsync(p => p.UserId == "other"), "cancellation propagates without saving");
            }
            await HttpAsync(connection, lesson, puzzle, catalog[1].Activities.Single(a => a.Type == ActivityType.Lesson).Id);
            await using (var db = new ApplicationDbContext(options))
                await db.Database.ExecuteSqlRawAsync("DBCC CHECKDB WITH NO_INFOMSGS");
            Console.WriteLine($"LESSON VIDEO SQL SERVER PASSED: {checks} assertions; DBCC CHECKDB passed");
        }
        finally
        {
            if (created)
            {
                SqlConnection.ClearAllPools();
                if (!name.StartsWith("CodyPlus_LessonVideo_", StringComparison.Ordinal) || name.Length != "CodyPlus_LessonVideo_".Length + 32)
                    throw new InvalidOperationException("Unsafe cleanup target.");
                await using var cleanup = master.CreateCommand();
                cleanup.CommandText = $"ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]";
                await cleanup.ExecuteNonQueryAsync();
                Console.WriteLine("Disposable lesson-video database removed: " + name);
            }
        }
    }

    private static async Task HttpAsync(string connection, int lesson, int puzzle, int locked)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing", Args = [] });
        builder.Configuration.Sources.Clear();
        var jwt = new JwtOptions { Issuer = "LessonVideoChecks", Audience = "LessonVideoChecks", Key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) };
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Jwt:Issuer"] = jwt.Issuer, ["Jwt:Audience"] = jwt.Audience, ["Jwt:Key"] = jwt.Key });
        builder.Logging.ClearProviders(); builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddDbContext<ApplicationDbContext>(o => o.UseSqlServer(connection));
        builder.Services.AddIdentityServices(); builder.Services.AddJwtAuthentication(builder.Configuration);
        builder.Services.AddRepositories(); LessonVideoTestFixtures.Register(builder.Services);
        builder.Services.AddScoped<IStudentProgressService, StudentProgressService>();
        builder.Services.AddScoped<LessonVideoProgressService>();
        builder.Services.AddControllers().AddApplicationPart(typeof(LessonsController).Assembly);
        builder.Services.AddSwaggerDocumentation();
        await using var app = builder.Build(); app.UseAuthentication(); app.UseAuthorization(); app.MapControllers(); app.MapOpenApi();
        await app.StartAsync();
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
            async Task<HttpResponseMessage> Send(HttpMethod method, string path, string? user = "other", object? body = null)
            {
                using var request = new HttpRequestMessage(method, path);
                if (user is not null)
                {
                    await using var scope = app.Services.CreateAsyncScope();
                    var account = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users.AsNoTracking().SingleAsync(u => u.Id == user);
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", new TokenService(Options.Create(jwt)).CreateAccessToken(account, ["User"]).AccessToken);
                }
                if (body is not null) request.Content = JsonContent.Create(body);
                return await http.SendAsync(request);
            }
            var route = $"/api/lessons/activities/{lesson}/watch-progress";
            foreach (var method in new[] { HttpMethod.Get, HttpMethod.Post })
            {
                using var anonymous = await Send(method, route, null, method == HttpMethod.Post ? Request("7gjpcyBICwM", [new(0, 10)]) : null);
                Check(anonymous.StatusCode == HttpStatusCode.Unauthorized, "HTTP anonymous " + method + " rejected");
            }
            using (var inactive = await Send(HttpMethod.Get, route, "deactivated")) Check(inactive.StatusCode == HttpStatusCode.Unauthorized, "HTTP deactivated JWT rejected");
            foreach (var (id, status, value) in new[] { (int.MaxValue, 404, "ActivityNotFound"), (puzzle, 400, "NotLesson"), (locked, 409, "Locked") })
            {
                using var response = await Send(HttpMethod.Get, $"/api/lessons/activities/{id}/watch-progress");
                await Expect(response, status, value);
            }
            using (var read = await Send(HttpMethod.Get, route + "?userId=student"))
            {
                var body = await Expect(read, 200);
                Check(body.GetProperty("watchedSeconds").GetDecimal() == 0, "HTTP query userId cannot read another student's coverage");
                Check(body.EnumerateObject().Select(p => p.Name).Order().SequenceEqual(new[] { "activityId", "stageId", "youtubeVideoId", "durationSeconds", "watchedSeconds", "watchedPercentage", "requiredPercentage", "canComplete", "isCompleted" }.Order()), "exact shared response schema");
            }
            using (var invalid = await Send(HttpMethod.Post, route, body: Request("7gjpcyBICwM", [new(0, 10), new(30, 20)]))) await Expect(invalid, 400, "InvalidRanges");
            using (var missing = await Send(HttpMethod.Post, route, body: new { youtubeVideoId = "7gjpcyBICwM", ranges = new[] { new { endSeconds = 10 } } })) await Expect(missing, 400);
            using (var mismatch = await Send(HttpMethod.Post, route, body: Request("abcdefghijk", [new(0, 10)]))) await Expect(mismatch, 409, "VideoMismatch");
            using (var below = await Send(HttpMethod.Post, $"/api/student-progress/activities/{lesson}/complete-lesson")) await Expect(below, 409, "WatchRequirementNotMet");
            using (var save = await Send(HttpMethod.Post, route + "?userId=student", body: Request("7gjpcyBICwM", [new(0, 123.3m)])))
                Check((await Expect(save, 200)).GetProperty("canComplete").GetBoolean(), "HTTP exact coverage eligible");
            using (var completion = await Send(HttpMethod.Post, $"/api/student-progress/activities/{lesson}/complete-lesson")) await Expect(completion, 200, "Completed");
            using (var repeat = await Send(HttpMethod.Post, $"/api/student-progress/activities/{lesson}/complete-lesson")) await Expect(repeat, 200, "AlreadyCompleted");
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                Check(await db.UserActivityProgresses.CountAsync(p => p.UserId == "other" && p.ActivityId == lesson) == 1,
                    "HTTP write query userId cannot redirect completion ownership");
                var configured = app.Services.GetRequiredService<IOptions<LessonVideoOptions>>().Value;
                var firstVideo = configured.Stages[1]; configured.Stages.Remove(1);
                try
                {
                    using var missingConfig = await Send(HttpMethod.Get, route, "conflict");
                    await Expect(missingConfig, 503, "VideoNotConfigured");
                    using var legacy = await Send(HttpMethod.Post, $"/api/student-progress/activities/{lesson}/complete-lesson", "legacy");
                    await Expect(legacy, 200, "AlreadyCompleted");
                }
                finally { configured.Stages[1] = firstVideo; }
            }
            using (var tooMany = await Send(HttpMethod.Post, route, body: Request("7gjpcyBICwM", Enumerable.Repeat(new LessonVideoRange(0, 1), 101))))
                await Expect(tooMany, 400);
            using (var oversizedRequest = new HttpRequestMessage(HttpMethod.Post, route))
            {
                await using var scope = app.Services.CreateAsyncScope();
                var account = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users.SingleAsync(u => u.Id == "other");
                oversizedRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", new TokenService(Options.Create(jwt)).CreateAccessToken(account, ["User"]).AccessToken);
                oversizedRequest.Content = new StringContent("{\"youtubeVideoId\":\"7gjpcyBICwM\",\"ranges\":[],\"padding\":\"" + new string('x', 17000) + "\"}", Encoding.UTF8, "application/json");
                using var response = await http.SendAsync(oversizedRequest);
                Check((int)response.StatusCode == 413, "HTTP 16 KB request limit");
            }
            var openapi = await http.GetFromJsonAsync<JsonElement>("/openapi/v1.json");
            var documented = openapi.GetProperty("paths").GetProperty("/api/lessons/activities/{activityId}/watch-progress");
            Check(documented.GetProperty("get").GetProperty("responses").TryGetProperty("200", out _)
                && documented.GetProperty("post").GetProperty("responses").TryGetProperty("409", out _)
                && openapi.GetProperty("paths").GetProperty("/api/student-progress/activities/{activityId}/complete-lesson").GetProperty("post").GetProperty("responses").TryGetProperty("503", out _), "generated OpenAPI watch and completion metadata");
            var badRequestContent = documented.GetProperty("post").GetProperty("responses").GetProperty("400").GetProperty("content");
            Check(badRequestContent.TryGetProperty("application/json", out _) && badRequestContent.TryGetProperty("application/problem+json", out _),
                "OpenAPI documents both 400 business and field-validation bodies");
            var schemas = openapi.GetProperty("components").GetProperty("schemas");
            Check(schemas.GetProperty("LessonWatchProgressResponse").GetProperty("properties").TryGetProperty("youtubeVideoId", out _)
                && schemas.GetProperty("SaveLessonWatchProgressRequest").GetProperty("properties").TryGetProperty("youtubeVideoId", out _),
                "OpenAPI preserves exact approved youtubeVideoId casing");
        }
        finally { await app.StopAsync(); }
    }

    private static SaveLessonWatchProgressRequest Request(string video, IEnumerable<LessonVideoRange> ranges) => new()
    { YouTubeVideoId = video, Ranges = ranges.Select(r => new LessonWatchRangeRequest { StartSeconds = r.StartSeconds, EndSeconds = r.EndSeconds }).ToList() };

    private static async Task<JsonElement> Expect(HttpResponseMessage response, int status, string? code = null)
    {
        var text = await response.Content.ReadAsStringAsync();
        if ((int)response.StatusCode != status) throw new InvalidOperationException($"Lesson API {response.RequestMessage?.RequestUri?.AbsolutePath}: expected {status}, got {(int)response.StatusCode}; response {text[..Math.Min(text.Length, 250)]}");
        var json = JsonSerializer.Deserialize<JsonElement>(text, JsonOptions);
        Check(code is null || json.GetProperty("status").GetString() == code, "HTTP " + status + " " + code);
        return json;
    }

    private static void Check(bool value, string name)
    { if (!value) throw new InvalidOperationException("FAIL LessonVideo: " + name); Interlocked.Increment(ref checks); Console.WriteLine("PASS LessonVideo: " + name); }

    private sealed class ForceVersionConflict : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var row = eventData.Context!.ChangeTracker.Entries<UserLessonVideoProgress>().SingleOrDefault(e => e.State == EntityState.Modified);
            if (row is not null)
            {
                // A real competing SQL UPDATE advances rowversion without changing coverage.
                await eventData.Context.Database.ExecuteSqlInterpolatedAsync($"UPDATE UserLessonVideoProgresses SET WatchedRangesJson=WatchedRangesJson WHERE UserId={row.Entity.UserId} AND ActivityId={row.Entity.ActivityId}", cancellationToken);
            }
            return result;
        }
    }

    private sealed class SaveGate(bool completion) : SaveChangesInterceptor
    {
        private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int arrived;
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var matches = completion ? eventData.Context!.ChangeTracker.Entries<UserActivityProgress>().Any(e => e.State == EntityState.Added)
                : eventData.Context!.ChangeTracker.Entries<UserLessonVideoProgress>().Any(e => e.State is EntityState.Added or EntityState.Modified);
            if (matches && Interlocked.Increment(ref arrived) <= 2)
            {
                if (arrived == 2) ready.TrySetResult();
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);
            }
            return result;
        }
    }
}
