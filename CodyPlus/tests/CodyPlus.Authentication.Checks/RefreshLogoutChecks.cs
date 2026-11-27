using System.Data.Common;
using System.Security.Cryptography;
using CodyPlus.BLL.Services.Achievements;
using CodyPlus.BLL.Services.Authentication;
using CodyPlus.BLL.Services.Email;
using CodyPlus.DAL.Data;
using CodyPlus.DAL.DTOs.Achievements;
using CodyPlus.DAL.Models;
using CodyPlus.PL.Extensions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

internal static class RefreshLogoutChecks
{
    public static async Task RunAsync(bool sqlServer)
    {
        var database = "CodyPlus_RefreshLogout_" + Guid.NewGuid().ToString("N");
        const string masterConnection = "Server=(localdb)\\MSSQLLocalDB;Database=master;Integrated Security=True;Encrypt=True;TrustServerCertificate=True;Connect Timeout=10";
        var created = false;
        await using var sqlite = new SqliteConnection("Data Source=:memory:");
        try
        {
            if (sqlServer)
            {
                await using var master = new SqlConnection(masterConnection);
                await master.OpenAsync();
                await using var identity = master.CreateCommand();
                identity.CommandText = "SELECT DB_NAME(), CONVERT(int, SERVERPROPERTY('IsLocalDB')), CONVERT(nvarchar(128), SERVERPROPERTY('MachineName'))";
                await using (var reader = await identity.ExecuteReaderAsync())
                {
                    if (!await reader.ReadAsync() || reader.GetString(0) != "master" || reader.GetInt32(1) != 1
                        || !string.Equals(reader.GetString(2), Environment.MachineName, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("LocalDB identity check failed; no writes authorized.");
                }
                identity.CommandText = "SELECT COUNT(*) FROM sys.databases WHERE name=@name";
                identity.Parameters.AddWithValue("@name", database);
                if (Convert.ToInt32(await identity.ExecuteScalarAsync()) != 0)
                    throw new InvalidOperationException("Disposable database name already exists.");
                identity.Parameters.Clear();
                identity.CommandText = $"CREATE DATABASE [{database}]";
                await identity.ExecuteNonQueryAsync();
                created = true;
                Console.WriteLine("Isolated LocalDB database created: " + database);
            }
            else await sqlite.OpenAsync();

            var gate = new CoordinationGate();
            var failure = new FailReplacementSave();
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddDbContext<ApplicationDbContext>(o =>
            {
                if (sqlServer) o.UseSqlServer(new SqlConnectionStringBuilder(masterConnection) { InitialCatalog = database }.ConnectionString);
                else o.UseSqlite(sqlite);
                o.AddInterceptors(gate, failure);
            });
            if (!sqlServer) services.AddScoped<ApplicationDbContext>(sp => new VerificationDbContext(sp.GetRequiredService<DbContextOptions<ApplicationDbContext>>()));
            services.AddIdentityServices();
            services.AddDataProtection().UseEphemeralDataProtectionProvider();
            services.AddRepositories();
            services.Configure<JwtOptions>(o => { o.Issuer = "RefreshLogoutChecks"; o.Audience = "RefreshLogoutChecks"; o.Key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)); });
            services.Configure<EmailConfirmationOptions>(o => o.PublicBaseUrl = "https://example.invalid");
            services.AddScoped<ITokenService, TokenService>();
            services.AddScoped<AuthenticationService>();
            services.AddSingleton<ConfirmationEmailResendCooldown>();
            services.AddSingleton<IEmailSender, NoEmail>();
            services.AddSingleton<IAchievementService, NoAchievements>();
            await using var provider = services.BuildServiceProvider();

            async Task<T> Scope<T>(Func<IServiceProvider, Task<T>> action)
            { await using var scope = provider.CreateAsyncScope(); return await action(scope.ServiceProvider); }
            Task<AuthenticationSession?> Refresh(string raw) => Scope(sp => sp.GetRequiredService<AuthenticationService>().RefreshAsync(raw));
            Task Logout(string raw) => Scope(async sp => { await sp.GetRequiredService<AuthenticationService>().LogoutAsync(raw); return true; });
            Task<List<RefreshToken>> Rows(string userId) => Scope(sp => sp.GetRequiredService<ApplicationDbContext>().RefreshTokens.AsNoTracking().Where(t => t.UserId == userId).ToListAsync());
            async Task VerifySqlWaitAsync()
            {
                await using var observer = new SqlConnection(new SqlConnectionStringBuilder(masterConnection) { InitialCatalog = database }.ConnectionString);
                await observer.OpenAsync();
                await using var query = observer.CreateCommand();
                query.CommandText = "SELECT COUNT(*) FROM sys.dm_tran_locks WHERE resource_type='APPLICATION' AND resource_database_id=DB_ID() AND request_status='WAIT'";
                for (var attempt = 0; attempt < 100; attempt++)
                {
                    if (Convert.ToInt32(await query.ExecuteScalarAsync()) > 0) return;
                    await Task.Delay(20);
                }
                throw new InvalidOperationException("The competing SQL transaction did not observably wait on the application lock.");
            }
            static string Hash(string raw) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(raw)));
            async Task<AuthenticationSession> Login(string email) => await Scope(async sp =>
                (await sp.GetRequiredService<AuthenticationService>().LoginAsync(new() { Email = email, Password = "Fixture1!Password" })).Session
                ?? throw new InvalidOperationException("Isolated fixture login failed."));

            await Scope(async sp =>
            {
                await sp.GetRequiredService<ApplicationDbContext>().Database.EnsureCreatedAsync();
                var roles = sp.GetRequiredService<RoleManager<IdentityRole>>();
                foreach (var role in new[] { "User", "Admin" })
                {
                    if (!(await roles.CreateAsync(new(role))).Succeeded) throw new InvalidOperationException("Role fixture failed.");
                    var user = new ApplicationUser { Id = role, UserName = role + "@example.invalid", Email = role + "@example.invalid", FullName = "Synthetic " + role, EmailConfirmed = true };
                    var users = sp.GetRequiredService<UserManager<ApplicationUser>>();
                    if (!(await users.CreateAsync(user, "Fixture1!Password")).Succeeded || !(await users.AddToRoleAsync(user, role)).Succeeded)
                        throw new InvalidOperationException("Identity fixture failed.");
                }
                return true;
            });

            foreach (var role in new[] { "User", "Admin" })
            {
                var email = role + "@example.invalid";
                var other = await Login(email);
                var original = await Login(email);
                Check(original.Response.User.Roles.SequenceEqual(new[] { role }), role + " login retains role contract");
                var rotated = await Refresh(original.RawRefreshToken) ?? throw new InvalidOperationException("Rotation failed.");
                await Logout(rotated.RawRefreshToken);
                Check(await Refresh(rotated.RawRefreshToken) is null, role + " normal rotation then logout revokes replacement");

                original = await Login(email);
                await Logout(original.RawRefreshToken);
                Check(await Refresh(original.RawRefreshToken) is null, role + " logout then refresh is rejected");

                original = await Login(email);
                failure.Arm();
                try
                {
                    await Refresh(original.RawRefreshToken);
                    throw new InvalidOperationException("Injected persistence failure did not reach the caller.");
                }
                catch (IOException) { }
                var rolledBack = (await Rows(role)).Single(t => t.TokenHash == Hash(original.RawRefreshToken));
                Check(rolledBack.RevokedAt is null && rolledBack.ReplacedByTokenHash is null
                    && await Refresh(original.RawRefreshToken) is not null,
                    role + " failed replacement save atomically rolls back original consumption");

                original = await Login(email);
                rotated = await Refresh(original.RawRefreshToken) ?? throw new InvalidOperationException("Rotation failed.");
                Check(await Refresh(original.RawRefreshToken) is null && (await Rows(role)).Single(t => t.TokenHash == Hash(rotated.RawRefreshToken)).RevokedAt is null,
                    role + " replay rejection does not revoke a live replacement");
                await Logout(original.RawRefreshToken);
                Check(await Refresh(rotated.RawRefreshToken) is null, role + " stale original logout follows replacement");

                original = await Login(email);
                var chain = new List<string> { original.RawRefreshToken };
                for (var generation = 0; generation < 5; generation++)
                    chain.Add((await Refresh(chain[^1]) ?? throw new InvalidOperationException("Rotation failed.")).RawRefreshToken);
                await Logout(chain[1]); // Logout with a rotated ancestor, not only the root.
                var persisted = await Rows(role);
                Check(persisted.Where(t => chain.Select(Hash).Contains(t.TokenHash)).All(t => t.RevokedAt is not null),
                    role + " five-generation chain is fully revoked via a rotated ancestor");
                foreach (var token in chain) Check(await Refresh(token) is null, role + " revoked generation cannot refresh");
                await Logout(chain[1]);
                Check((await Rows(role)).Single(t => t.TokenHash == Hash(other.RawRefreshToken)).RevokedAt is null,
                    role + " repeated logout preserves unrelated device session");

                if (sqlServer)
                {
                    // Force overlap while the first transaction owns the actual SQL application lock.
                    for (var repeat = 0; repeat < 3; repeat++)
                    {
                        original = await Login(email);
                        gate.Arm();
                        var refresh = Refresh(original.RawRefreshToken);
                        await gate.Held.Task.WaitAsync(TimeSpan.FromSeconds(8));
                        var logout = Logout(original.RawRefreshToken);
                        await gate.SecondAttempt.Task.WaitAsync(TimeSpan.FromSeconds(8));
                        await VerifySqlWaitAsync();
                        gate.Release.TrySetResult(true);
                        var replacement = await refresh;
                        await logout;
                        Check(replacement is not null && await Refresh(replacement.RawRefreshToken) is null,
                            role + " SQL overlap refresh-first/logout-original leaves no active replacement");
                        Check((await Rows(role)).All(t => t.TokenHash != Hash(replacement!.RawRefreshToken) || t.RevokedAt is not null),
                            role + " fresh context confirms SQL revocation committed");

                        original = await Login(email);
                        gate.Arm();
                        logout = Logout(original.RawRefreshToken);
                        await gate.Held.Task.WaitAsync(TimeSpan.FromSeconds(8));
                        refresh = Refresh(original.RawRefreshToken);
                        await gate.SecondAttempt.Task.WaitAsync(TimeSpan.FromSeconds(8));
                        await VerifySqlWaitAsync();
                        gate.Release.TrySetResult(true);
                        await logout;
                        Check(await refresh is null, role + " SQL overlap logout-first prevents rotation");

                        original = await Login(email);
                        gate.Arm();
                        var first = Refresh(original.RawRefreshToken);
                        await gate.Held.Task.WaitAsync(TimeSpan.FromSeconds(8));
                        var second = Refresh(original.RawRefreshToken);
                        await gate.SecondAttempt.Task.WaitAsync(TimeSpan.FromSeconds(8));
                        await VerifySqlWaitAsync();
                        gate.Release.TrySetResult(true);
                        var winners = await Task.WhenAll(first, second);
                        Check(winners.Count(x => x is not null) == 1, role + " SQL overlapping refresh has exactly one winner");

                        original = await Login(email);
                        chain = [original.RawRefreshToken];
                        for (var i = 0; i < 3; i++) chain.Add((await Refresh(chain[^1]))!.RawRefreshToken);
                        gate.Arm();
                        refresh = Refresh(chain[^1]);
                        await gate.Held.Task.WaitAsync(TimeSpan.FromSeconds(8));
                        logout = Logout(chain[0]);
                        await gate.SecondAttempt.Task.WaitAsync(TimeSpan.FromSeconds(8));
                        await VerifySqlWaitAsync();
                        gate.Release.TrySetResult(true);
                        replacement = await refresh;
                        await logout;
                        Check(replacement is not null && await Refresh(replacement.RawRefreshToken) is null,
                            role + " SQL stale ancestor logout revokes concurrently added later generation");
                    }
                }
                Check((await Rows(role)).Single(t => t.TokenHash == Hash(other.RawRefreshToken)).RevokedAt is null,
                    role + " unrelated device session remains active after all races");
                Check(await Refresh(other.RawRefreshToken) is not null, role + " unrelated device can still rotate");
            }
            Console.WriteLine(sqlServer ? "SQL SERVER REFRESH/LOGOUT CHECKS PASSED" : "SQLITE SEMANTIC CHECKS PASSED; SQL SERVER CONCURRENCY NOT CLAIMED");
        }
        finally
        {
            if (created)
            {
                // Only the random database successfully created by this invocation is eligible for cleanup.
                if (!database.StartsWith("CodyPlus_RefreshLogout_", StringComparison.Ordinal) || database.Length != "CodyPlus_RefreshLogout_".Length + 32)
                    throw new InvalidOperationException("Cleanup identity guard failed.");
                SqlConnection.ClearAllPools();
                await using var master = new SqlConnection(masterConnection);
                await master.OpenAsync();
                await using var command = master.CreateCommand();
                command.CommandText = $"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}];";
                await command.ExecuteNonQueryAsync();
                Console.WriteLine("Created disposable LocalDB database cleaned up.");
            }
        }
    }

    private static void Check(bool condition, string label)
    { if (!condition) throw new InvalidOperationException("FAIL Refresh/Logout: " + label); Console.WriteLine("PASS Refresh/Logout: " + label); }

    private sealed class NoEmail : IEmailSender
    { public Task SendEmailAsync(string recipientEmail, string subject, string htmlBody, CancellationToken cancellationToken = default) => throw new InvalidOperationException("Email is forbidden in this fixture."); }
    private sealed class NoAchievements : IAchievementService
    {
        public Task AwardEligibleAsync(string userId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<AchievementsResponse> GetAsync(string userId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
    private sealed class FailReplacementSave : SaveChangesInterceptor
    {
        private int armed;
        public void Arm() => Interlocked.Exchange(ref armed, 1);
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<RefreshToken>().Any(e => e.State == EntityState.Added)
                && Interlocked.Exchange(ref armed, 0) == 1)
                throw new IOException("Synthetic replacement persistence failure.");
            return ValueTask.FromResult(result);
        }
    }
    private sealed class CoordinationGate : DbCommandInterceptor
    {
        private int attempts;
        private bool armed;
        public TaskCompletionSource<bool> Held { get; private set; } = NewSignal();
        public TaskCompletionSource<bool> SecondAttempt { get; private set; } = NewSignal();
        public TaskCompletionSource<bool> Release { get; private set; } = NewSignal();
        private static TaskCompletionSource<bool> NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Arm() { attempts = 0; Held = NewSignal(); SecondAttempt = NewSignal(); Release = NewSignal(); armed = true; }
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (armed && command.CommandText.Contains("Refresh session coordination unavailable", StringComparison.Ordinal)
                && Interlocked.Increment(ref attempts) == 2) SecondAttempt.TrySetResult(true);
            return ValueTask.FromResult(result);
        }
        public override async ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            int result, CancellationToken cancellationToken = default)
        {
            if (armed && command.CommandText.Contains("Refresh session coordination unavailable", StringComparison.Ordinal) && Volatile.Read(ref attempts) == 1)
            {
                Held.TrySetResult(true);
                await Release.Task.WaitAsync(TimeSpan.FromSeconds(9), cancellationToken);
                armed = false;
            }
            return result;
        }
    }
}
