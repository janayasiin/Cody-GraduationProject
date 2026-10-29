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
    private static readonly string[] ExpectedMigrations =
    [
        "20260929143853_InitialIdentity",
        "20260929154102_RenameIdentityTables",
        "20260929164347_AddRefreshTokens",
        "20260929210650_AddPasswordResetChallenges",
        "20261001161141_AddStageFoundation",
        "20261009180215_RemoveStageDisplayContent",
        "20261013195008_AddUserActivityProgress",
        "20261018213733_AddPuzzleActivities",
        "20261022194452_AddCodingChallenges",
        "20261027180444_AddCodingChallengeHintHistory",
        "20261029181055_AddAccountBio",
        "20261029184344_AddAchievements"
    ];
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
        // GetMigrations reads assembly metadata only. Do this before any connection or database creation.
        await using (var inventoryContext = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(BuildConnectionString(AllowedLocalDbInstance, "master")).Options))
        {
            Check(inventoryContext.Database.GetMigrations().SequenceEqual(ExpectedMigrations, StringComparer.Ordinal),
                "the assembly contains exactly the 12 approved migrations in order (checked before database creation)");
        }

        var database = await CreateOptedInDatabaseAsync(args);
        if (database == null)
        {
            return;
        }

        try
        {
            await using (var context = database.CreateContext())
            {
                await context.Database.MigrateAsync();
                var applied = (await context.Database.GetAppliedMigrationsAsync()).ToArray();
                var pending = (await context.Database.GetPendingMigrationsAsync()).ToArray();
                Check(applied.SequenceEqual(ExpectedMigrations, StringComparer.Ordinal) && pending.Length == 0,
                    "all existing EF Core migrations applied in order to the disposable database");
                Check(applied[^1] == ExpectedMigrations[^1],
                    "AddAchievements is the last applied migration");
            }

            await VerifyCombinedSchemaAsync(database);

            Console.WriteLine("PASS: disposable SQL Server migration-chain verification completed.");
        }
        finally
        {
            await database.DisposeAsync();
        }
    }

    private static async Task VerifyCombinedSchemaAsync(DisposableSqlDatabase database)
    {
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        // Metadata reads only, against the same generated database that this run owns.
        async Task VerifyColumns(string table, (string Name, string Type, int Bytes, bool Nullable, bool Identity)[] expected,
            bool exactCount = true)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT c.name, t.name, c.max_length, c.is_nullable, c.is_identity FROM sys.columns c INNER JOIN sys.types t ON t.user_type_id=c.user_type_id WHERE c.object_id=OBJECT_ID(@table, 'U');";
            command.Parameters.AddWithValue("@table", "dbo." + table);
            var actual = new Dictionary<string, (string Type, int Bytes, bool Nullable, bool Identity)>(StringComparer.Ordinal);
            await using (var reader = await command.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    actual.Add(reader.GetString(0), (reader.GetString(1), reader.GetInt16(2), reader.GetBoolean(3), reader.GetBoolean(4)));
                }
            }
            Check(actual.Count > 0 && (!exactCount || actual.Count == expected.Length), table + " exists with expected column count");
            foreach (var column in expected)
            {
                Check(actual.TryGetValue(column.Name, out var value)
                    && value == (column.Type, column.Bytes, column.Nullable, column.Identity),
                    table + "." + column.Name + " type/length/nullability/identity matches migration");
            }
        }

        await VerifyColumns("CodingChallengeHints",
        [
            ("Id", "int", 4, false, true), ("UserId", "nvarchar", 900, false, false),
            ("ActivityId", "int", 4, false, false), ("HintNumber", "int", 4, false, false),
            ("Status", "int", 4, false, false), ("HintText", "nvarchar", 2400, true, false),
            ("RequestId", "uniqueidentifier", 16, false, false), ("ReservationId", "uniqueidentifier", 16, false, false),
            ("CreatedAt", "datetimeoffset", 10, false, false), ("GeneratedAt", "datetimeoffset", 10, true, false),
            ("ReservationExpiresAt", "datetimeoffset", 10, true, false)
        ]);
        // SQL Server reports nvarchar length in bytes: 200 characters = 400 bytes.
        await VerifyColumns("Users", [("Bio", "nvarchar", 400, true, false)], exactCount: false);
        await VerifyColumns("UserAchievements",
        [
            ("Id", "int", 4, false, true), ("UserId", "nvarchar", 900, false, false),
            ("Code", "int", 4, false, false), ("EarnedAt", "datetimeoffset", 10, false, false)
        ]);
        await VerifyColumns("UserLoginDays",
        [
            ("Id", "int", 4, false, true), ("UserId", "nvarchar", 900, false, false),
            ("Date", "date", 3, false, false), ("FirstSuccessfulLoginAt", "datetimeoffset", 10, false, false)
        ]);

        static string Normalize(string? expression) => System.Text.RegularExpressions.Regex
            .Replace(expression ?? string.Empty, @"[\s\[\]\(\)]", string.Empty).ToUpperInvariant();

        async Task VerifyIndexes(string table, (string Name, bool Unique, bool Primary, string Columns, string? Filter)[] expected)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT i.name, i.is_unique, i.is_primary_key, i.filter_definition, i.is_disabled, c.name FROM sys.indexes i INNER JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id INNER JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE i.object_id=OBJECT_ID(@table, 'U') AND ic.key_ordinal>0 ORDER BY i.name, ic.key_ordinal;";
            command.Parameters.AddWithValue("@table", "dbo." + table);
            var actual = new Dictionary<string, (bool Unique, bool Primary, string? Filter, bool Disabled, List<string> Columns)>();
            await using (var reader = await command.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    var name = reader.GetString(0);
                    if (!actual.ContainsKey(name))
                    {
                        actual.Add(name, (reader.GetBoolean(1), reader.GetBoolean(2), reader.IsDBNull(3) ? null : reader.GetString(3),
                            reader.GetBoolean(4), []));
                    }
                    actual[name].Columns.Add(reader.GetString(5));
                }
            }
            Check(actual.Count == expected.Length, table + " expected index inventory");
            foreach (var index in expected)
            {
                Check(actual.TryGetValue(index.Name, out var value) && value.Unique == index.Unique && value.Primary == index.Primary
                    && !value.Disabled && string.Join(",", value.Columns) == index.Columns && Normalize(value.Filter) == Normalize(index.Filter),
                    index.Name + " ordered keys/uniqueness/primary-key/filter/enabled state");
            }
        }
        await VerifyIndexes("CodingChallengeHints",
        [
            ("PK_CodingChallengeHints", true, true, "Id", null),
            ("IX_CodingChallengeHints_ActivityId", false, false, "ActivityId", null),
            ("IX_CodingChallengeHints_UserId_ActivityId_HintNumber", true, false, "UserId,ActivityId,HintNumber", null),
            ("IX_CodingChallengeHints_UserId_ActivityId_RequestId", true, false, "UserId,ActivityId,RequestId", null),
            ("IX_CodingChallengeHints_UserId_ActivityId_Status", true, false, "UserId,ActivityId,Status", "[Status] = 1")
        ]);
        await VerifyIndexes("UserAchievements",
        [
            ("PK_UserAchievements", true, true, "Id", null),
            ("IX_UserAchievements_UserId_Code", true, false, "UserId,Code", null)
        ]);
        await VerifyIndexes("UserLoginDays",
        [
            ("PK_UserLoginDays", true, true, "Id", null),
            ("IX_UserLoginDays_UserId_Date", true, false, "UserId,Date", null)
        ]);

        async Task VerifyChecks(string table, Dictionary<string, string> expected)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT name, definition, is_disabled, is_not_trusted FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID(@table, 'U');";
            command.Parameters.AddWithValue("@table", "dbo." + table);
            var count = 0;
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                count++;
                var actualDefinition = Normalize(reader.GetString(1));
                var matchesDefinition = expected.TryGetValue(reader.GetString(0), out var definition)
                    && actualDefinition == Normalize(definition);
                if (reader.GetString(0) == "CK_CodingChallengeHints_Status")
                {
                    // IN may be retained or expanded in either order by SQL Server.
                    matchesDefinition = actualDefinition == Normalize("[Status] IN (1, 2)")
                        || actualDefinition == Normalize("[Status] = 1 OR [Status] = 2")
                        || actualDefinition == Normalize("[Status] = 2 OR [Status] = 1");
                }
                Check(matchesDefinition && !reader.GetBoolean(2) && !reader.GetBoolean(3),
                    table + " check constraint definition/enabled/trusted: " + reader.GetString(0));
            }
            Check(count == expected.Count, table + " expected check-constraint inventory");
        }
        await VerifyChecks("CodingChallengeHints", new Dictionary<string, string>
        {
            ["CK_CodingChallengeHints_Content"] = "([Status] = 1 AND [HintText] IS NULL AND [GeneratedAt] IS NULL) OR ([Status] = 2 AND [HintText] IS NOT NULL AND [GeneratedAt] IS NOT NULL)",
            // SQL Server canonicalizes BETWEEN and IN to comparisons in sys.check_constraints.
            ["CK_CodingChallengeHints_HintNumber"] = "[HintNumber] >= 1 AND [HintNumber] <= 3",
            ["CK_CodingChallengeHints_Status"] = "[Status] = 1 OR [Status] = 2"
        });
        await VerifyChecks("UserAchievements", new Dictionary<string, string>
        {
            ["CK_UserAchievements_Code"] = "[Code] >= 1 AND [Code] <= 6"
        });
        await VerifyChecks("UserLoginDays", new Dictionary<string, string>());

        async Task VerifyForeignKeys(string table, (string Name, string Column, string Target)[] expected)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT fk.name, pc.name, rs.name, rt.name, rc.name, fk.delete_referential_action_desc, fk.update_referential_action_desc, fk.is_disabled, fk.is_not_trusted FROM sys.foreign_keys fk INNER JOIN sys.foreign_key_columns fc ON fc.constraint_object_id=fk.object_id INNER JOIN sys.columns pc ON pc.object_id=fc.parent_object_id AND pc.column_id=fc.parent_column_id INNER JOIN sys.tables rt ON rt.object_id=fc.referenced_object_id INNER JOIN sys.schemas rs ON rs.schema_id=rt.schema_id INNER JOIN sys.columns rc ON rc.object_id=fc.referenced_object_id AND rc.column_id=fc.referenced_column_id WHERE fk.parent_object_id=OBJECT_ID(@table, 'U');";
            command.Parameters.AddWithValue("@table", "dbo." + table);
            var actual = new List<(string Name, string Column, string Target)>();
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                Check(reader.GetString(2) == "dbo" && reader.GetString(4) == "Id" && reader.GetString(5) == "CASCADE"
                    && reader.GetString(6) == "NO_ACTION" && !reader.GetBoolean(7) && !reader.GetBoolean(8),
                    reader.GetString(0) + " referenced schema/key, cascade delete, enabled/trusted state");
                actual.Add((reader.GetString(0), reader.GetString(1), reader.GetString(3)));
            }
            Check(actual.Count == expected.Length && expected.All(actual.Contains), table + " exact foreign-key inventory");
        }
        await VerifyForeignKeys("CodingChallengeHints",
        [
            ("FK_CodingChallengeHints_Activities_ActivityId", "ActivityId", "Activities"),
            ("FK_CodingChallengeHints_Users_UserId", "UserId", "Users")
        ]);
        await VerifyForeignKeys("UserAchievements", [("FK_UserAchievements_Users_UserId", "UserId", "Users")]);
        await VerifyForeignKeys("UserLoginDays", [("FK_UserLoginDays_Users_UserId", "UserId", "Users")]);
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
