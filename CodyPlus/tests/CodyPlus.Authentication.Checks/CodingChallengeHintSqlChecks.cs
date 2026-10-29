using System.Security.Cryptography;
using System.Text;
using CodyPlus.BLL.Mapping;
using CodyPlus.BLL.Services.CodingChallenges;
using CodyPlus.BLL.Services.StudentProgress;
using CodyPlus.DAL.Data;
using CodyPlus.DAL.DTOs.CodingChallenges;
using CodyPlus.DAL.Models;
using CodyPlus.DAL.Repository;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

internal static class CodingChallengeHintSqlChecks
{
    private const string CreateDatabaseOptIn = "--allow-create-coding-challenge-hints-test-db";
    private const string ServerEnvironmentVariable = "CODYPLUS_HINT_SQL_CHECKS_SERVER";
    private const string AllowedLocalDbInstance = @"(localdb)\MSSQLLocalDB";
    private const string DatabasePrefix = "CodyPlus_HintIntegrationTest_";
    private const string LatestHintMigration = "20261027180444_AddCodingChallengeHintHistory";
    private const string PrimaryUser = "hint-sql-primary";
    private const string OtherUser = "hint-sql-other";
    private const string RecoveryUser = "hint-sql-recovery";
    private const string RaceUser = "hint-sql-race";
    private const string LockUser = "hint-sql-lock";

    public static async Task RunAsync(string[] args)
    {
        var database = await CreateOptedInDatabaseAsync(args);
        if (database == null)
        {
            return;
        }

        MapsterConfig.RegisterMappings();
        try
        {
            await using (var context = database.CreateContext())
            {
                await context.Database.EnsureCreatedAsync();
                await SeedAsync(context);
            }

            await RunHintChecksAsync(database);
            Console.WriteLine("PASS: hint-specific SQL Server integration checks completed.");
        }
        finally
        {
            await database.DisposeAsync();
        }
    }

    public static async Task RunMigrationChainAsync(string[] args)
    {
        var database = await CreateOptedInDatabaseAsync(args);
        if (database == null)
        {
            return;
        }

        try
        {
            await using (var context = database.CreateContext())
            {
                var migrations = context.Database.GetMigrations().ToArray();
                if (migrations.Length == 0 || migrations[^1] != LatestHintMigration)
                {
                    throw new InvalidOperationException("The expected current migration chain was not found.");
                }

                await context.Database.MigrateAsync();
                var applied = (await context.Database.GetAppliedMigrationsAsync()).ToArray();
                var pending = (await context.Database.GetPendingMigrationsAsync()).ToArray();
                Check(applied.SequenceEqual(migrations, StringComparer.Ordinal) && pending.Length == 0,
                    "all existing EF Core migrations applied in order to the disposable database");
                Check(applied[^1] == LatestHintMigration,
                    "the CodingChallengeHintHistory migration is the last applied migration");
            }

            Console.WriteLine("PASS: disposable SQL Server migration-chain verification completed.");
        }
        finally
        {
            await database.DisposeAsync();
        }
    }

    private static async Task<DisposableSqlDatabase?> CreateOptedInDatabaseAsync(string[] args)
    {
        if (!HasTrueOption(args, CreateDatabaseOptIn))
        {
            Console.Error.WriteLine($"SQL checks were not run. Re-run with {CreateDatabaseOptIn} true and {ServerEnvironmentVariable} set to a local default-instance host or {AllowedLocalDbInstance}.");
            return null;
        }

        var server = Environment.GetEnvironmentVariable(ServerEnvironmentVariable);
        if (!IsAllowedLocalTarget(server))
        {
            Console.Error.WriteLine($"SQL checks were not run. {ServerEnvironmentVariable} must explicitly name this machine's local SQL Server default instance (for example localhost or .) or {AllowedLocalDbInstance}.");
            return null;
        }

        var databaseName = DatabasePrefix + Guid.NewGuid().ToString("N");
        if (!System.Text.RegularExpressions.Regex.IsMatch(databaseName,
            "^CodyPlus_HintIntegrationTest_[0-9a-f]{32}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant))
        {
            throw new InvalidOperationException("Generated database name did not match the test-only naming convention.");
        }

        var masterConnectionString = BuildConnectionString(server!, "master");
        var databaseCreated = false;
        try
        {
            await using var connection = new SqlConnection(masterConnectionString);
            await connection.OpenAsync();
            await using (var check = connection.CreateCommand())
            {
                check.CommandText = "SELECT DB_ID(@databaseName);";
                check.Parameters.AddWithValue("@databaseName", databaseName);
                if (await check.ExecuteScalarAsync() is not null and not DBNull)
                {
                    throw new InvalidOperationException("The randomly generated test database name already exists; refusing to reuse it.");
                }
            }

            await using (var create = connection.CreateCommand())
            {
                create.CommandText = $"CREATE DATABASE [{databaseName}];";
                await create.ExecuteNonQueryAsync();
                databaseCreated = true;
            }

            return new DisposableSqlDatabase(server!, databaseName, masterConnectionString, databaseCreated);
        }
        catch
        {
            if (databaseCreated)
            {
                await DropExactDatabaseAsync(masterConnectionString, databaseName);
            }

            throw;
        }
    }

    private static bool HasTrueOption(string[] args, string option)
    {
        for (var index = 0; index < args.Length - 1; index++)
        {
            if (string.Equals(args[index], option, StringComparison.OrdinalIgnoreCase)
                && string.Equals(args[index + 1], "true", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static void RunOfflineTargetChecks()
    {
        string[] allowed = [".", "localhost", "(local)", "127.0.0.1", "::1", Environment.MachineName,
            AllowedLocalDbInstance, @"(LOCALDB)\mssqllocaldb"];
        foreach (var target in allowed)
        {
            Check(IsAllowedLocalTarget(target), "approved local SQL target accepted offline");
        }

        string?[] rejected = [null, "", " ", "remote.example.invalid", @"localhost\SQLEXPRESS",
            @"(localdb)\ProjectModels", @"(localdb)\CodyPlusLessonChecks", @"(localdb)\MSSQLLocalDBExtra",
            @"(localdb)\.\MSSQLLocalDB", @"(localdb)\MSSQLLocalDB;Database=CodyPlusDb",
            @"(localdb)\MSSQLLocalDB,1433", @"np:(localdb)\MSSQLLocalDB", "tcp:localhost", "localhost,1433"];
        foreach (var target in rejected)
        {
            Check(!IsAllowedLocalTarget(target), "unapproved SQL target rejected offline");
        }

        foreach (var target in new[] { "localhost", AllowedLocalDbInstance })
        {
            var connection = new SqlConnectionStringBuilder(BuildConnectionString(target, DatabasePrefix + Guid.NewGuid().ToString("N")));
            Check(connection.IntegratedSecurity && connection.Encrypt == SqlConnectionEncryptOption.Mandatory
                && !connection.TrustServerCertificate && !connection.Pooling,
                "Integrated Security, encryption and certificate validation preserved offline");
        }
    }

    private static bool IsAllowedLocalTarget(string? server)
    {
        if (string.IsNullOrWhiteSpace(server) || server.Length > 255)
        {
            return false;
        }

        var candidate = server.Trim();
        if (candidate.Equals(AllowedLocalDbInstance, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (candidate.Contains('\\') || candidate.Contains(',') || candidate.Contains('/')
            || candidate.Contains(';') || candidate.Contains('=') || candidate.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase)
            || candidate.StartsWith("np:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return candidate.Equals(".", StringComparison.OrdinalIgnoreCase)
            || candidate.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || candidate.Equals("(local)", StringComparison.OrdinalIgnoreCase)
            || candidate.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
            || candidate.Equals("::1", StringComparison.OrdinalIgnoreCase)
            || candidate.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase);
    }

    private static string BuildConnectionString(string server, string database)
    {
        var builder = new SqlConnectionStringBuilder
        {
            DataSource = server,
            InitialCatalog = database,
            IntegratedSecurity = true,
            Encrypt = true,
            TrustServerCertificate = false,
            ConnectTimeout = 5,
            Pooling = false,
            ApplicationName = "CodyPlusHintIntegrationChecks"
        };
        return builder.ConnectionString;
    }

    private static async Task SeedAsync(ApplicationDbContext context)
    {
        context.Users.AddRange(
            NewUser(PrimaryUser), NewUser(OtherUser), NewUser(RecoveryUser), NewUser(RaceUser), NewUser(LockUser));

        var rewards = new[] { 10, 15, 20, 25, 30 };
        for (var stageOrder = 1; stageOrder <= 5; stageOrder++)
        {
            var stage = new Stage { Order = stageOrder };
            for (var activityOrder = 1; activityOrder <= 5; activityOrder++)
            {
                stage.Activities.Add(new Activity
                {
                    Order = activityOrder,
                    Type = (ActivityType)activityOrder,
                    XpReward = rewards[activityOrder - 1]
                });
            }
            context.Stages.Add(stage);
        }

        await context.SaveChangesAsync();
        var stages = await new StageRepository(context).GetWithActivitiesAsync();
        var orderedActivities = stages.OrderBy(stage => stage.Order)
            .SelectMany(stage => stage.Activities.OrderBy(activity => activity.Order)).ToList();
        foreach (var stage in stages)
        {
            var activity = stage.Activities.Single(item => item.Type == ActivityType.CodingChallenge);
            context.CodingChallenges.Add(new CodingChallenge
            {
                ActivityId = activity.Id,
                Topic = $"Stage {stage.Order} C++ topic",
                ProblemStatement = "Use the current topic to solve the exercise.",
                TestCases = [new CodingChallengeTestCase
                {
                    Order = 1,
                    Input = "test-input",
                    ExpectedOutput = "test-output",
                    IsHidden = true
                }]
            });
        }

        var users = new[] { PrimaryUser, OtherUser, RecoveryUser, RaceUser, LockUser };
        var secondStageChallenge = stages.Single(stage => stage.Order == 2).Activities
            .Single(activity => activity.Type == ActivityType.CodingChallenge);
        var prerequisites = orderedActivities.TakeWhile(activity => activity.Id != secondStageChallenge.Id).ToList();
        foreach (var userId in users)
        {
            foreach (var activity in prerequisites)
            {
                context.UserActivityProgresses.Add(new UserActivityProgress
                {
                    UserId = userId,
                    ActivityId = activity.Id
                });
            }
        }

        await context.SaveChangesAsync();
    }

    private static ApplicationUser NewUser(string id)
    {
        return new ApplicationUser
        {
            Id = id,
            UserName = id,
            NormalizedUserName = id.ToUpperInvariant(),
            Email = $"{id}@example.invalid",
            NormalizedEmail = $"{id}@example.invalid".ToUpperInvariant(),
            SecurityStamp = Guid.NewGuid().ToString("N"),
            ConcurrencyStamp = Guid.NewGuid().ToString("N"),
            FullName = id
        };
    }

    private static async Task RunHintChecksAsync(DisposableSqlDatabase database)
    {
        var stages = await LoadStagesAsync(database);
        var firstChallenge = stages.Single(stage => stage.Order == 1).Activities
            .Single(activity => activity.Type == ActivityType.CodingChallenge);
        var secondChallenge = stages.Single(stage => stage.Order == 2).Activities
            .Single(activity => activity.Type == ActivityType.CodingChallenge);
        var gemini = new DeterministicGeminiClient();

        var firstRequest = Guid.NewGuid();
        var first = await RequestHintAsync(database, gemini, PrimaryUser, firstChallenge.Id, firstRequest);
        Check(first.Status == CodingChallengeActionStatus.Success && first.Response?.HintNumber == 1
            && first.Response.HintsUsed == 1 && first.Response.HintsRemaining == 2,
            "first successful generation persists hint 1");

        var callsAfterFirst = gemini.Calls;
        var replay = await RequestHintAsync(database, gemini, PrimaryUser, firstChallenge.Id, firstRequest);
        Check(replay.Status == CodingChallengeActionStatus.Success && replay.Response?.HintNumber == 1
            && replay.Response.Hint == first.Response!.Hint && gemini.Calls == callsAfterFirst,
            "same request ID replays the persisted response without another Gemini call");

        var second = await RequestHintAsync(database, gemini, PrimaryUser, firstChallenge.Id, Guid.NewGuid());
        var third = await RequestHintAsync(database, gemini, PrimaryUser, firstChallenge.Id, Guid.NewGuid());
        var fourth = await RequestHintAsync(database, gemini, PrimaryUser, firstChallenge.Id, Guid.NewGuid());
        Check(second.Response?.HintNumber == 2 && third.Response?.HintNumber == 3
            && third.Response.HintsRemaining == 0 && fourth.Status == CodingChallengeActionStatus.HintLimitReached,
            "three generated hints are allowed and the fourth is rejected");
        await using (var context = database.CreateContext())
        {
            var generatedCount = await context.CodingChallengeHints.CountAsync(item => item.UserId == PrimaryUser
                && item.ActivityId == firstChallenge.Id && item.Status == CodingChallengeHintStatus.Generated);
            var totalCount = await context.CodingChallengeHints.CountAsync(item => item.UserId == PrimaryUser
                && item.ActivityId == firstChallenge.Id);
            Check(generatedCount == 3 && totalCount == 3,
                "the rejected fourth request inserts no generated or pending hint row");
        }

        var history = await GetHistoryAsync(database, PrimaryUser, firstChallenge.Id);
        Check(history?.HintsUsed == 3 && history.HintsRemaining == 0
            && history.Hints.Select(item => item.HintNumber).SequenceEqual([1, 2, 3]),
            "hint history persists and is returned in hint-number order");

        var otherStudent = await RequestHintAsync(database, gemini, OtherUser, firstChallenge.Id, Guid.NewGuid());
        var otherActivity = await RequestHintAsync(database, gemini, PrimaryUser, secondChallenge.Id, Guid.NewGuid());
        Check(otherStudent.Response?.HintNumber == 1 && otherActivity.Response?.HintNumber == 1,
            "quota is isolated per student and per Coding Challenge activity");

        var failedGemini = new DeterministicGeminiClient { FailNext = true };
        var failed = await RequestHintAsync(database, failedGemini, RecoveryUser, firstChallenge.Id, Guid.NewGuid());
        await using (var context = database.CreateContext())
        {
            var remaining = await context.CodingChallengeHints.CountAsync(item => item.UserId == RecoveryUser
                && item.ActivityId == firstChallenge.Id);
            Check(failed.Status == CodingChallengeActionStatus.ProviderUnavailable && remaining == 0,
                "failed Gemini generation releases its reservation without consuming quota");
        }
        var recovered = await RequestHintAsync(database, gemini, RecoveryUser, firstChallenge.Id, Guid.NewGuid());
        Check(recovered.Status == CodingChallengeActionStatus.Success && recovered.Response?.HintNumber == 1,
            "a student can successfully retry after failed generation cleanup");

        await CheckConcurrentReservationsAsync(database, firstChallenge.Id);
        await CheckExpiredReservationRecoveryAsync(database, firstChallenge.Id);
        await CheckStaleReservationCompletionAsync(database, firstChallenge.Id);
        await CheckSqlApplicationLockTimeoutAsync(database, secondChallenge.Id);
    }

    private static async Task CheckConcurrentReservationsAsync(DisposableSqlDatabase database, int activityId)
    {
        var now = DateTimeOffset.UtcNow;
        var requestOne = Guid.NewGuid();
        var requestTwo = Guid.NewGuid();
        var results = await Task.WhenAll(
            ReserveAsync(database, RaceUser, activityId, requestOne, now, Guid.NewGuid()),
            ReserveAsync(database, RaceUser, activityId, requestTwo, now, Guid.NewGuid()));
        Check(results.Count(item => item.Status == CodingChallengeHintReservationStatus.Reserved) == 1
            && results.Count(item => item.Status == CodingChallengeHintReservationStatus.ExistingPending) == 1,
            "concurrent SQL reservation requests produce one owner and one in-progress result");
        await using var context = database.CreateContext();
        Check(await context.CodingChallengeHints.CountAsync(item => item.UserId == RaceUser
            && item.ActivityId == activityId && item.Status == CodingChallengeHintStatus.Pending) == 1,
            "concurrent reservation attempts persist only one pending hint slot");
    }

    private static async Task CheckExpiredReservationRecoveryAsync(DisposableSqlDatabase database, int activityId)
    {
        await using var context = database.CreateContext();
        var repository = new CodingChallengeHintRepository(context);
        var now = DateTimeOffset.UtcNow;
        var expiredRequest = Guid.NewGuid();
        var oldReservationId = Guid.NewGuid();
        var expired = await repository.ReserveAsync(RecoveryUser, activityId, expiredRequest,
            now.AddMinutes(-5), now.AddMinutes(-3), oldReservationId);
        var replacementRequest = Guid.NewGuid();
        var replacementReservationId = Guid.NewGuid();
        var reclaimed = await repository.ReserveAsync(RecoveryUser, activityId, replacementRequest,
            now, now.AddMinutes(2), replacementReservationId);
        Check(expired.Status == CodingChallengeHintReservationStatus.Reserved
            && reclaimed.Status == CodingChallengeHintReservationStatus.Reserved
            && reclaimed.Hint is not null
            && reclaimed.Hint?.Id == expired.Hint?.Id
            && reclaimed.Hint!.ReservationId == replacementReservationId,
            "expired pending reservation is recovered in the same hint slot");
    }

    private static async Task CheckStaleReservationCompletionAsync(DisposableSqlDatabase database, int activityId)
    {
        await using var context = database.CreateContext();
        var repository = new CodingChallengeHintRepository(context);
        var now = DateTimeOffset.UtcNow.AddMinutes(3);
        var oldRequestId = Guid.NewGuid();
        var oldReservationId = Guid.NewGuid();
        var expired = await repository.ReserveAsync(RecoveryUser, activityId, oldRequestId,
            now, now.AddMinutes(-3), oldReservationId);
        var currentRequestId = Guid.NewGuid();
        var currentReservationId = Guid.NewGuid();
        var current = await repository.ReserveAsync(RecoveryUser, activityId, currentRequestId,
            now, now.AddMinutes(2), currentReservationId);

        var staleResult = await repository.CompleteReservationAsync(expired.Hint!.Id, oldReservationId,
            RecoveryUser, activityId, oldRequestId, "stale generated text", now);
        await using var verificationContext = database.CreateContext();
        var stored = await verificationContext.CodingChallengeHints.AsNoTracking()
            .SingleAsync(item => item.Id == current.Hint!.Id);
        Check(staleResult == null && stored.Status == CodingChallengeHintStatus.Pending
            && stored.RequestId == currentRequestId && stored.ReservationId == currentReservationId,
            "stale completion cannot overwrite the newer reservation owner");
    }

    private static async Task CheckSqlApplicationLockTimeoutAsync(DisposableSqlDatabase database, int activityId)
    {
        var resource = CreateApplicationLockResource(LockUser, activityId);
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "DECLARE @result int; EXEC @result = sys.sp_getapplock @Resource=@resource, @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=0; SELECT @result;";
            command.Parameters.AddWithValue("@resource", resource);
            var result = Convert.ToInt32(await command.ExecuteScalarAsync());
            Check(result >= 0, "test acquired the SQL Server application lock in its own transaction");
        }

        var reservation = await ReserveAsync(database, LockUser, activityId, Guid.NewGuid(), DateTimeOffset.UtcNow,
            Guid.NewGuid());
        Check(reservation.Status == CodingChallengeHintReservationStatus.LockUnavailable,
            "actual SQL Server application-lock timeout maps to the retryable lock-unavailable status");
        await transaction.RollbackAsync();
        await using var context = database.CreateContext();
        Check(!await context.CodingChallengeHints.AnyAsync(item => item.UserId == LockUser && item.ActivityId == activityId),
            "application-lock timeout consumes no hint slot");
    }

    private static string CreateApplicationLockResource(string userId, int activityId)
    {
        var lockKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(userId + ":" + activityId)));
        return "CodyPlus:HintReservation:" + lockKey;
    }

    private static async Task<CodingChallengeHintReservation> ReserveAsync(DisposableSqlDatabase database,
        string userId, int activityId, Guid requestId, DateTimeOffset now, Guid reservationId)
    {
        await using var context = database.CreateContext();
        return await new CodingChallengeHintRepository(context).ReserveAsync(userId, activityId, requestId,
            now, now.AddMinutes(2), reservationId);
    }

    private static async Task<List<Stage>> LoadStagesAsync(DisposableSqlDatabase database)
    {
        await using var context = database.CreateContext();
        return await new StageRepository(context).GetWithActivitiesAsync();
    }

    private static async Task<CodingChallengeResult<CodingChallengeHintResponse>> RequestHintAsync(
        DisposableSqlDatabase database, IGeminiHintClient gemini, string userId, int activityId, Guid requestId)
    {
        await using var context = database.CreateContext();
        var service = new CodingChallengeService(new CodingChallengeRepository(context),
            new CodingChallengeHintRepository(context),
            new StudentProgressService(new StageRepository(context), new UserActivityProgressRepository(context)),
            new NeverJudge0Client(), gemini, Options.Create(new Judge0Options()));
        return await service.GetHintAsync(userId, activityId,
            new CodingChallengeHintRequest { RequestId = requestId, SourceCode = "int main() { return 0; }" }, default);
    }

    private static async Task<CodingChallengeHintHistoryResponse?> GetHistoryAsync(DisposableSqlDatabase database,
        string userId, int activityId)
    {
        await using var context = database.CreateContext();
        var service = new CodingChallengeService(new CodingChallengeRepository(context),
            new CodingChallengeHintRepository(context),
            new StudentProgressService(new StageRepository(context), new UserActivityProgressRepository(context)),
            new NeverJudge0Client(), new DeterministicGeminiClient(), Options.Create(new Judge0Options()));
        var response = await service.GetHintHistoryAsync(userId, activityId, default);
        return response.Response;
    }

    private static void Check(bool condition, string description)
    {
        if (!condition)
        {
            throw new InvalidOperationException("FAIL SQL hint integration check: " + description);
        }

        Console.WriteLine("PASS SQL hint: " + description);
    }

    private static async Task DropExactDatabaseAsync(string masterConnectionString, string databaseName)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(databaseName,
            "^CodyPlus_HintIntegrationTest_[0-9a-f]{32}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant))
        {
            throw new InvalidOperationException("Refusing cleanup because the database name is outside the test-only convention.");
        }

        await using var connection = new SqlConnection(masterConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"IF DB_ID(N'{databaseName}') IS NOT NULL BEGIN ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{databaseName}]; END;";
        await command.ExecuteNonQueryAsync();
    }

    private sealed class DisposableSqlDatabase : IAsyncDisposable
    {
        private readonly string _masterConnectionString;
        private readonly bool _createdByThisRun;

        public DisposableSqlDatabase(string server, string name, string masterConnectionString, bool createdByThisRun)
        {
            Server = server;
            Name = name;
            _masterConnectionString = masterConnectionString;
            _createdByThisRun = createdByThisRun;
            ConnectionString = BuildConnectionString(server, name);
        }

        public string Server { get; }
        public string Name { get; }
        public string ConnectionString { get; }
        public ApplicationDbContext CreateContext() => new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(ConnectionString).Options);

        public async ValueTask DisposeAsync()
        {
            if (_createdByThisRun)
            {
                await DropExactDatabaseAsync(_masterConnectionString, Name);
            }
        }
    }

    private sealed class DeterministicGeminiClient : IGeminiHintClient
    {
        private int _calls;
        private int _failNext;
        public int Calls => Volatile.Read(ref _calls);
        public bool FailNext { set => Interlocked.Exchange(ref _failNext, value ? 1 : 0); }

        public Task<string> GetHintAsync(string topic, string problemStatement, string sourceCode, int hintNumber,
            IReadOnlyList<string> previousHints, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            if (Interlocked.Exchange(ref _failNext, 0) == 1)
            {
                throw new CodingChallengeProviderException("MockGemini");
            }

            return Task.FromResult($"Deterministic test hint {hintNumber}.");
        }
    }

    private sealed class NeverJudge0Client : IJudge0Client
    {
        public Task<Judge0ExecutionResult> ExecuteAsync(string sourceCode, string? stdin,
            CancellationToken cancellationToken) => throw new InvalidOperationException("Judge0 must not be called by hint SQL checks.");
    }
}
