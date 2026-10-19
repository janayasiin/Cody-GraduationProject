using CodyPlus.BLL.Services.Puzzles;
using CodyPlus.DAL.Data;
using CodyPlus.DAL.Repository;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace CodyPlus.PL.Commands;

public static class PuzzleImportCommand
{
    public sealed record Request(string Path, bool AllowProduction, string? Server, string? Database,
        bool AllowUnverifiedSqlCertificate = false);

    // Deliberately inspect command-line arguments, never configuration/environment opt-in values.
    public static Request? Parse(string[] args)
    {
        string[] names = ["--import-puzzle-content", "--allow-production-puzzle-import",
            "--confirm-puzzle-server", "--confirm-puzzle-database", "--allow-unverified-sql-certificate"];
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index < args.Length; index++)
        {
            var split = args[index].Split('=', 2);
            if (!names.Contains(split[0], StringComparer.Ordinal)) { continue; }
            var value = split.Length == 2 ? split[1] : ++index < args.Length ? args[index] : null;
            if (string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal)
                || !values.TryAdd(split[0], value))
            {
                throw new ArgumentException("Puzzle import options require one nonempty value each.");
            }
        }
        if (values.Count == 0) { return null; }
        if (!values.TryGetValue(names[0], out var path))
        {
            throw new ArgumentException("An explicit --import-puzzle-content path is required.");
        }
        var allowProduction = false;
        if (values.TryGetValue(names[1], out var allow) && !bool.TryParse(allow, out allowProduction))
        {
            throw new ArgumentException("Production opt-in must be true or false.");
        }
        var allowUnverifiedCertificate = false;
        if (values.TryGetValue(names[4], out var unverified) && !bool.TryParse(unverified, out allowUnverifiedCertificate))
        {
            throw new ArgumentException("Unverified SQL certificate opt-in must be true or false.");
        }
        return new Request(path, allowProduction, values.GetValueOrDefault(names[2]), values.GetValueOrDefault(names[3]),
            allowUnverifiedCertificate);
    }

    public static void ValidateTarget(Request request, string environment, string connectionString)
    {
        var connection = new SqlConnectionStringBuilder(connectionString);
        if (string.IsNullOrWhiteSpace(connection.DataSource) || string.IsNullOrWhiteSpace(connection.InitialCatalog))
        {
            throw new ArgumentException("A server and database must be explicitly configured.");
        }
        if (environment == Environments.Development)
        {
            if (!connection.DataSource.StartsWith("(localdb)\\", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Development imports require LocalDB.");
            }
            return;
        }
        if (environment != Environments.Production || !request.AllowProduction)
        {
            throw new ArgumentException("Production imports require explicit command-line opt-in.");
        }
        if (!string.Equals(request.Server, connection.DataSource, StringComparison.Ordinal)
            || !string.Equals(request.Database, connection.InitialCatalog, StringComparison.Ordinal))
        {
            throw new ArgumentException("The command-line target confirmation must exactly match the configured server and database.");
        }
        if (connection.Encrypt == SqlConnectionEncryptOption.Optional || connection.PersistSecurityInfo)
        {
            throw new ArgumentException("Production imports require encryption and Persist Security Info=False.");
        }
        if (connection.TrustServerCertificate && !request.AllowUnverifiedSqlCertificate)
        {
            throw new ArgumentException("TrustServerCertificate=True requires explicit --allow-unverified-sql-certificate true.");
        }
    }

    public static async Task<bool> TryRunAsync(WebApplicationBuilder builder, string[] args)
    {
        var step = "command-line validation";
        try
        {
            var request = Parse(args);
            if (request == null) { return false; }
            // This branch builds only import dependencies. It never starts HTTP, seeding, JWT, or SMTP.
            builder.Logging.ClearProviders();
            step = "target configuration validation";
            var connection = builder.Configuration.GetConnectionString("DefaultConnection")
                ?? throw new ArgumentException("DefaultConnection is required.");
            ValidateTarget(request, builder.Environment.EnvironmentName, connection);
            if (builder.Environment.IsProduction() && request.AllowUnverifiedSqlCertificate
                && new SqlConnectionStringBuilder(connection).TrustServerCertificate)
            {
                Console.Error.WriteLine("WARNING: Unverified SQL certificate explicitly allowed for this import only. "
                    + "With Encrypt=True, traffic is encrypted but the SQL Server certificate identity is NOT validated.");
            }
            step = "reading the reviewed content file";
            await using var stream = File.OpenRead(request.Path);
            builder.Services.AddDbContext<ApplicationDbContext>(options => options.UseSqlServer(connection));
            builder.Services.AddScoped<IStageRepository, StageRepository>();
            builder.Services.AddScoped<IPuzzleRepository, PuzzleRepository>();
            builder.Services.AddScoped<PuzzleContentImporter>();
            await using var app = builder.Build();
            await using var scope = app.Services.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            step = "migration history verification";
            ValidateMigrationHistory(context.Database.GetMigrations(), await context.Database.GetAppliedMigrationsAsync());
            step = "content validation and transactional import";
            await scope.ServiceProvider.GetRequiredService<PuzzleContentImporter>().ImportAsync(stream, CancellationToken.None);
            Console.WriteLine("Puzzle import succeeded. Existing content was preserved. No migrations were applied.");
            return true;
        }
        catch (Exception)
        {
            // SQL/parser exceptions can contain connection or content details; never print them here.
            Console.Error.WriteLine($"Puzzle import failed during {step}. Check the documented prerequisites. No migrations were applied.");
            Environment.ExitCode = 1;
            return true; // A failed import must never fall through to normal API startup.
        }
    }

    public static void ValidateMigrationHistory(IEnumerable<string> knownMigrations, IEnumerable<string> appliedMigrations)
    {
        var known = knownMigrations.ToHashSet(StringComparer.Ordinal);
        if (known.Count == 0 || !known.SetEquals(appliedMigrations))
        {
            throw new InvalidOperationException("The database migration history must match this release before importing.");
        }
    }
}
