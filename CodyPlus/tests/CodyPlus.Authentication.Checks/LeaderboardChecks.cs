using System.Data.Common;
using System.Text.Json;
using CodyPlus.BLL.Mapping;
using CodyPlus.BLL.Services.Leaderboard;
using CodyPlus.BLL.Services.StudentProgress;
using CodyPlus.DAL.Data;
using CodyPlus.DAL.Models;
using CodyPlus.DAL.Repository;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

internal static class LeaderboardChecks
{
    public static async Task RunAsync()
    {
        MapsterConfig.RegisterMappings();
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var commands = new QueryCounter();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).AddInterceptors(commands).Options;
        await using (var setup = new ApplicationDbContext(options))
        {
            await setup.Database.EnsureCreatedAsync();
            setup.Roles.AddRange(new IdentityRole { Id = "user-role", Name = "User", NormalizedName = "USER" },
                new IdentityRole { Id = "admin-role", Name = "Admin", NormalizedName = "ADMIN" });
            var activities = new List<Activity>();
            int[] rewards = [10, 15, 20, 25, 30];
            for (var order = 1; order <= 5; order++)
            {
                var stage = new Stage { Id = order * 17, Order = order };
                for (var index = 0; index < 5; index++)
                {
                    var activity = new Activity { Id = order * 100 + index * 3, Order = index + 1,
                        Type = (ActivityType)(index + 1), XpReward = rewards[index] };
                    activities.Add(activity);
                    stage.Activities.Add(activity);
                }
                setup.Stages.Add(stage);
            }
            var students = new Dictionary<string, int> { ["a"] = 450, ["b"] = 390, ["c"] = 390, ["d"] = 280,
                ["z"] = 0, ["unconfirmed"] = 500, ["both-roles"] = 500, ["admin-only"] = 500, ["no-role"] = 500 };
            for (var index = 0; index < 22; index++) { students.Add($"m{index:D2}", 0); }
            foreach (var (id, xp) in students)
            {
                setup.Users.Add(new ApplicationUser { Id = id, FullName = id is "b" or "c" ? "Same display name" : "Student " + id,
                    UserName = id, Email = id + "@example.invalid", EmailConfirmed = id != "unconfirmed" });
                if (id is not "admin-only" and not "no-role")
                {
                    setup.UserRoles.Add(new IdentityUserRole<string> { UserId = id, RoleId = "user-role" });
                }
                if (id is "admin-only" or "both-roles")
                {
                    setup.UserRoles.Add(new IdentityUserRole<string> { UserId = id, RoleId = "admin-role" });
                }
                var subsets = new Dictionary<int, List<Activity>> { [0] = [] };
                foreach (var activity in activities)
                {
                    foreach (var (sum, subset) in subsets.ToArray())
                    {
                        if (!subsets.ContainsKey(sum + activity.XpReward))
                        {
                            subsets.Add(sum + activity.XpReward, [.. subset, activity]);
                        }
                    }
                }
                foreach (var activity in subsets[xp])
                {
                    setup.UserActivityProgresses.Add(new UserActivityProgress { UserId = id, Activity = activity,
                        CompletedAt = DateTimeOffset.UtcNow });
                }
                var count = id == "a" ? 3 : id == "b" ? 1 : id == "c" ? 2 : 0;
                for (var number = 1; number <= count; number++)
                {
                    setup.UserAchievements.Add(new UserAchievement { UserId = id, Code = (AchievementCode)number,
                        EarnedAt = DateTimeOffset.UtcNow });
                }
            }
            await setup.SaveChangesAsync();
        }
        await using var db = new ApplicationDbContext(options);
        var progressRowsBefore = await db.UserActivityProgresses.CountAsync();
        var awardsBefore = await db.UserAchievements.CountAsync();
        var service = new LeaderboardService(new LeaderboardRepository(db));
        commands.Reads = 0;
        commands.Writes = 0;
        var top = await service.GetAsync("d", 3);
        Check(commands.Reads == 1 && commands.Writes == 0, "one database-side query, no N+1 or writes");
        Check(commands.LastQuery.Contains("RANK() OVER") && commands.LastQuery.Contains("ROW_NUMBER() OVER")
            && commands.LastQuery.Contains("WHERE Position <= @"), "ranking and limiting stay in parameterized SQL");
        Check(top.Entries.Select(row => row.TotalXp).SequenceEqual([450, 390, 390]), "XP descending order");
        Check(top.Entries.Select(row => row.Rank).SequenceEqual([1L, 2L, 2L]) && top.CurrentStudent?.Rank == 4,
            "competition ranks 1,2,2,4 including caller outside top results");
        Check(top.Entries[1].EarnedAchievementsCount == 1 && top.Entries[2].EarnedAchievementsCount == 2,
            "stable ID ordering for equal XP and duplicate display names");
        Check(top.Entries[0].EarnedAchievementsCount == 3 && top.Entries[0].TotalXp == 450,
            "separate achievement aggregate never multiplies XP");
        Check(top.CurrentStudent!.TotalXp == 280 && top.CurrentStudent.IsCurrentUser && top.Entries.All(row => !row.IsCurrentUser),
            "outside caller has independent row and correct XP");
        var inside = await service.GetAsync("b", 3);
        Check(inside.CurrentStudent?.Rank == 2 && inside.Entries.Count(row => row.IsCurrentUser) == 1
            && inside.Entries[1].IsCurrentUser, "caller inside list is identified by JWT identity");
        var defaultResult = await service.GetAsync("z");
        Check(defaultResult.Entries.Count == 20 && defaultResult.CurrentStudent?.Rank == 5
            && defaultResult.CurrentStudent.TotalXp == 0, "default top20 and zero-XP caller outside cutoff");
        var all = await service.GetAsync("z", 100);
        Check(all.Entries.Count == 27 && all.Entries.Any(row => row.TotalXp == 0), "eligible zero-XP students included");
        foreach (var user in new[] { "unconfirmed", "both-roles", "admin-only", "no-role", "missing" })
        {
            Check((await service.GetAsync(user, 100)).CurrentStudent == null, "ineligible caller has null currentStudent: " + user);
        }
        foreach (var limit in new[] { 2, 101 })
        {
            var rejected = false;
            try { await service.GetAsync("a", limit); }
            catch (ArgumentOutOfRangeException) { rejected = true; }
            Check(rejected, "invalid service limit rejected");
        }
        var progressService = new StudentProgressService(new StageRepository(db), new UserActivityProgressRepository(db));
        foreach (var user in new[] { "a", "b", "c", "d", "z" })
        {
            var progress = await progressService.GetProgressAsync(user);
            Check((await service.GetAsync(user)).CurrentStudent!.TotalXp == progress.TotalXp,
                "leaderboard XP equals existing Student Progress for " + user);
        }
        using (var json = JsonDocument.Parse(JsonSerializer.Serialize(all, new JsonSerializerOptions(JsonSerializerDefaults.Web))))
        {
            var names = json.RootElement.GetProperty("entries")[0].EnumerateObject().Select(property => property.Name).OrderBy(name => name);
            Check(names.SequenceEqual(new[] { "displayName", "earnedAchievementsCount", "isCurrentUser", "rank", "totalXp" }),
                "response exposes only five approved public fields");
        }
        Check(!db.ChangeTracker.HasChanges() && !db.ChangeTracker.Entries().Any(), "projection reads never track entities");
        Check(await db.UserActivityProgresses.CountAsync() == progressRowsBefore && await db.UserAchievements.CountAsync() == awardsBefore,
            "reading preserves persisted completion and award counts");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var cancelled = false;
        try { await service.GetAsync("a", 20, cancellation.Token); }
        catch (OperationCanceledException) { cancelled = true; }
        Check(cancelled, "cancellation reaches database query");
        await db.UserRoles.ExecuteDeleteAsync();
        var empty = await service.GetAsync("a");
        Check(empty.Entries.Count == 0 && empty.CurrentStudent == null, "empty eligible population handled");
        await StudentProgressChecks.RunAsync();
        Console.WriteLine("Leaderboard offline checks passed using disposable SQLite only.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) { throw new Exception("FAIL Leaderboard: " + message); }
        Console.WriteLine("PASS Leaderboard: " + message);
    }

    private sealed class QueryCounter : DbCommandInterceptor
    {
        public int Reads { get; set; }
        public int Writes { get; set; }
        public string LastQuery { get; private set; } = string.Empty;
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Reads++;
            LastQuery = command.CommandText;
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Writes++;
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
