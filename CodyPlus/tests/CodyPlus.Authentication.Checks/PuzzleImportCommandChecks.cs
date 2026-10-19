using CodyPlus.PL.Commands;

internal static class PuzzleImportCommandChecks
{
    public static async Task RunAsync()
    {
        const string server = "sql.example.invalid";
        const string database = "PuzzleReviewOnly";
        const string connection = "Server=sql.example.invalid;Database=PuzzleReviewOnly;Encrypt=True;TrustServerCertificate=False";
        var request = new PuzzleImportCommand.Request("reviewed.json", true, server, database);
        Check(PuzzleImportCommand.Parse([]) == null, "normal startup does not request import");
        var parsed = PuzzleImportCommand.Parse(["--import-puzzle-content", "reviewed.json",
            "--allow-production-puzzle-import=true", "--confirm-puzzle-server", server,
            "--confirm-puzzle-database", database]);
        Check(parsed == request, "explicit CLI options parsed");
        var unverifiedRequest = request with { AllowUnverifiedSqlCertificate = true };
        const string unverifiedConnection = "Server=sql.example.invalid;Database=PuzzleReviewOnly;Encrypt=True;TrustServerCertificate=True";
        Check(PuzzleImportCommand.Parse(["--import-puzzle-content", "reviewed.json",
            "--allow-production-puzzle-import", "true", "--confirm-puzzle-server", server,
            "--confirm-puzzle-database", database, "--allow-unverified-sql-certificate", "true"]) == unverifiedRequest,
            "certificate exception requires explicit CLI flag");
        Reject(() => PuzzleImportCommand.Parse(["--import-puzzle-content", "a", "--allow-unverified-sql-certificate", "yes"]));
        Reject(() => PuzzleImportCommand.Parse(["--import-puzzle-content", "a", "--allow-unverified-sql-certificate"]));
        Reject(() => PuzzleImportCommand.Parse(["--import-puzzle-content", "a", "--allow-unverified-sql-certificate", "true",
            "--allow-unverified-sql-certificate", "false"]));
        Reject(() => PuzzleImportCommand.Parse(["--allow-unverified-sql-certificate", "true"]));
        var explicitlyFalse = PuzzleImportCommand.Parse(["--import-puzzle-content", "reviewed.json",
            "--allow-production-puzzle-import", "true", "--confirm-puzzle-server", server,
            "--confirm-puzzle-database", database, "--allow-unverified-sql-certificate=false"])!;
        Reject(() => PuzzleImportCommand.ValidateTarget(explicitlyFalse, Environments.Production, unverifiedConnection));
        PuzzleImportCommand.ValidateTarget(unverifiedRequest, Environments.Production, unverifiedConnection);
        Reject(() => PuzzleImportCommand.ValidateTarget(unverifiedRequest with { AllowProduction = false }, Environments.Production, unverifiedConnection));
        Reject(() => PuzzleImportCommand.ValidateTarget(unverifiedRequest with { Server = "other" }, Environments.Production, unverifiedConnection));
        Reject(() => PuzzleImportCommand.ValidateTarget(unverifiedRequest with { Database = null }, Environments.Production, unverifiedConnection));
        Reject(() => PuzzleImportCommand.ValidateTarget(unverifiedRequest, Environments.Production, unverifiedConnection.Replace("Encrypt=True", "Encrypt=False")));
        Reject(() => PuzzleImportCommand.ValidateTarget(unverifiedRequest, Environments.Production, unverifiedConnection + ";Persist Security Info=True"));
        Check(true, "unverified certificate accepted only with opt-in, encryption and existing production safeguards");
        Reject(() => PuzzleImportCommand.Parse(["--allow-production-puzzle-import", "true"]));
        Reject(() => PuzzleImportCommand.Parse(["--import-puzzle-content"]));
        Reject(() => PuzzleImportCommand.Parse(["--import-puzzle-content", "a", "--import-puzzle-content", "b"]));
        Reject(() => PuzzleImportCommand.Parse(["--import-puzzle-content", "a", "--allow-production-puzzle-import", "yes"]));
        PuzzleImportCommand.ValidateTarget(request, Environments.Production, connection);
        PuzzleImportCommand.ValidateTarget(request with { AllowProduction = false }, Environments.Development,
            @"Server=(localdb)\CodyPlusLessonChecks;Database=Test;Encrypt=False");
        Reject(() => PuzzleImportCommand.ValidateTarget(request with { AllowProduction = false }, Environments.Production, connection));
        Reject(() => PuzzleImportCommand.ValidateTarget(request with { Server = "other" }, Environments.Production, connection));
        Reject(() => PuzzleImportCommand.ValidateTarget(request with { Database = "other" }, Environments.Production, connection));
        Reject(() => PuzzleImportCommand.ValidateTarget(request, Environments.Staging, connection));
        Reject(() => PuzzleImportCommand.ValidateTarget(request, Environments.Development, connection));
        Reject(() => PuzzleImportCommand.ValidateTarget(request, Environments.Production, connection.Replace("Encrypt=True", "Encrypt=False")));
        Reject(() => PuzzleImportCommand.ValidateTarget(request, Environments.Production, connection.Replace("TrustServerCertificate=False", "TrustServerCertificate=True")));
        Reject(() => PuzzleImportCommand.ValidateTarget(request, Environments.Production, connection + ";Persist Security Info=True"));
        Reject(() => PuzzleImportCommand.ValidateTarget(request, Environments.Production, "Server=sql.example.invalid"));
        Check(true, "target/environment/opt-in/TLS guards pass without opening any connection");
        PuzzleImportCommand.ValidateMigrationHistory(["one", "two"], ["two", "one"]);
        Reject(() => PuzzleImportCommand.ValidateMigrationHistory(["one", "two"], ["one"]));
        Reject(() => PuzzleImportCommand.ValidateMigrationHistory(["one"], ["one", "unknown"]));
        Reject(() => PuzzleImportCommand.ValidateMigrationHistory([], []));
        Check(true, "migration history rejects missing/unknown migrations");

        WebApplicationBuilder Builder()
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
            builder.Configuration.Sources.Clear();
            builder.Logging.ClearProviders();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["import-puzzle-content"] = "must-not-import.json",
                ["allow-production-puzzle-import"] = "true",
                ["allow-unverified-sql-certificate"] = "true",
                ["ConnectionStrings:DefaultConnection"] = connection + ";Password=TEST_SENTINEL_NOT_A_REAL_SECRET"
            });
            return builder;
        }
        Check(!await PuzzleImportCommand.TryRunAsync(Builder(), []), "configuration-only import/opt-in ignored");
        var previousExit = Environment.ExitCode;
        var previousError = Console.Error;
        using var error = new StringWriter();
        try
        {
            Console.SetError(error);
            Check(await PuzzleImportCommand.TryRunAsync(Builder(), ["--import-puzzle-content", "reviewed.json"]),
                "missing production CLI opt-in stops startup before database access");
            Check(Environment.ExitCode == 1, "failed import has nonzero exit code");
            Check(!error.ToString().Contains("TEST_SENTINEL") && !error.ToString().Contains(server)
                && error.ToString().Contains("target configuration validation"), "safe failure output excludes connection/exception values");
            var unverifiedBuilder = Builder();
            unverifiedBuilder.Configuration["ConnectionStrings:DefaultConnection"] = unverifiedConnection;
            error.GetStringBuilder().Clear();
            await PuzzleImportCommand.TryRunAsync(unverifiedBuilder, ["--import-puzzle-content", "reviewed.json",
                "--allow-production-puzzle-import", "true", "--confirm-puzzle-server", server,
                "--confirm-puzzle-database", database]);
            Check(error.ToString().Contains("target configuration validation") && !error.ToString().Contains("WARNING"),
                "configuration-only certificate opt-in is ignored");
            error.GetStringBuilder().Clear();
            var warningBuilder = Builder();
            warningBuilder.Configuration["ConnectionStrings:DefaultConnection"] = unverifiedConnection + ";Password=TEST_SENTINEL_NOT_A_REAL_SECRET";
            // A nonexistent file stops execution before any database connection is possible.
            var missingPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "missing.json");
            await PuzzleImportCommand.TryRunAsync(warningBuilder, ["--import-puzzle-content", missingPath,
                "--allow-production-puzzle-import", "true", "--confirm-puzzle-server", server,
                "--confirm-puzzle-database", database, "--allow-unverified-sql-certificate", "true"]);
            Check(error.ToString().Contains("WARNING") && error.ToString().Contains("NOT validated")
                && error.ToString().Contains("reading the reviewed content file")
                && !error.ToString().Contains("TEST_SENTINEL") && !error.ToString().Contains(server),
                "explicit exception prints safe encryption/certificate warning before connecting");
        }
        finally
        {
            Console.SetError(previousError);
            Environment.ExitCode = previousExit;
        }
        Console.WriteLine("Puzzle import command checks passed. No database connections were opened.");
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (ArgumentException) { return; }
        catch (InvalidOperationException) { return; }
        throw new Exception("Expected Puzzle import guard rejection.");
    }

    private static void Check(bool value, string label)
    {
        if (!value) { throw new Exception("FAIL Puzzle CLI: " + label); }
        Console.WriteLine("PASS Puzzle CLI: " + label);
    }
}
