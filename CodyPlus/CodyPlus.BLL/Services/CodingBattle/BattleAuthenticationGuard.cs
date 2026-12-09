using System.Collections.Concurrent;
using System.Security.Claims;
using CodyPlus.DAL.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace CodyPlus.BLL.Services.CodingBattle;

// Authentication deadlines are independent of game simulation/time advancement.
public sealed record BattleAuthenticationClock(TimeProvider Provider);
public enum BattleAuthenticationLane { Transport, Cleanup, Issuance }
public sealed record BattleVerifiedAccount(string UserId, string SecurityStamp, bool HasUserRole)
{
    public bool Matches(ClaimsPrincipal? principal) => principal is not null
        && principal.FindAll("sub").Select(x => x.Value).SequenceEqual(new[] { UserId })
        && principal.FindAll("sst").Select(x => x.Value).SequenceEqual(new[] { SecurityStamp });
    public override string ToString() => "BattleVerifiedAccount (private validated identity)";
}
public sealed record BattleAuthenticationResult(BattleVerifiedAccount? Account, string? Error);

// Suppress provider exception text only within owned Battle account-validation work.
// Existing REST/learning queries retain their logging behavior.
public static class BattleAuthenticationLogScope
{
    private static readonly AsyncLocal<int> depth = new();
    public static bool Active => depth.Value > 0;
    internal static IDisposable Enter()
    { var previous = depth.Value; depth.Value++; return new Restore(previous); }
    private sealed class Restore(int previous) : IDisposable { public void Dispose() => depth.Value = previous; }
}

// Bounds work before it opens its own scope. A timed-out SQL operation retains its scope and
// permit until it actually ends; request teardown never disposes a context still doing I/O.
public sealed class BattleAuthenticationGuard(IServiceScopeFactory scopes, BattleAuthenticationClock clock,
    BattleOptions options, BattleSecurityDiagnostics diagnostics) : IAsyncDisposable
{
    public const int DeadlineSeconds = 3;
    public const int TransportSlots = 4;
    private readonly SemaphoreSlim[] slots = [new(TransportSlots), new(1), new(1)];
    private readonly int[] admitted = new int[3];
    private readonly ConcurrentDictionary<long, Pending> pending = new();
    private readonly CancellationTokenSource shutdown = new();
    private readonly object rateGate = new();
    private readonly object lifecycleGate = new();
    private readonly Dictionary<string, (long Started, int Count)> issuers = new(StringComparer.Ordinal);
    private long sequence, anonymousStarted = clock.Provider.GetTimestamp(), issuanceStarted = clock.Provider.GetTimestamp();
    private int anonymousCount, issuanceCount, active, stopping, disposed, cancellationFinished, backgroundFailures;
    private sealed class Pending
    {
        public readonly TaskCompletionSource<BattleAuthenticationResult> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Runner = Task.CompletedTask;
    }
    public int OutstandingWork => pending.Count;
    public int ActiveDatabaseWork => Volatile.Read(ref active);
    public int BackgroundFailures => Volatile.Read(ref backgroundFailures);
    public Task WaitForCurrentWorkAsync() => Task.WhenAll(pending.Values.Select(x => x.Completion.Task));
    public int IssuerPartitions { get { lock (rateGate) return issuers.Count; } }
    public bool AdmitAnonymous()
    {
        lock (rateGate)
        {
            var now = clock.Provider.GetTimestamp();
            if (clock.Provider.GetElapsedTime(anonymousStarted, now) >= TimeSpan.FromMinutes(1)) { anonymousStarted = now; anonymousCount = 0; }
            return ++anonymousCount <= 32;
        }
    }
    public bool AdmitIssuance(string verifiedUserId)
    {
        lock (rateGate)
        {
            var now = clock.Provider.GetTimestamp();
            foreach (var key in issuers.Where(x => clock.Provider.GetElapsedTime(x.Value.Started, now) >= TimeSpan.FromMinutes(1)).Select(x => x.Key).ToArray()) issuers.Remove(key);
            if (clock.Provider.GetElapsedTime(issuanceStarted, now) >= TimeSpan.FromMinutes(1)) { issuanceStarted = now; issuanceCount = 0; }
            if (!issuers.TryGetValue(verifiedUserId, out var issuer))
            {
                if (issuers.Count >= 64) return false;
                issuer = (now, 0);
            }
            if (issuer.Count >= 8 || issuanceCount >= 64) return false;
            issuers[verifiedUserId] = (issuer.Started, issuer.Count + 1); issuanceCount++; return true;
        }
    }
    public async Task<BattleAuthenticationResult> CheckAsync(ClaimsPrincipal principal, BattleAuthenticationLane lane, CancellationToken aborted)
    {
        var ids = principal.FindAll("sub").ToArray(); var stamps = principal.FindAll("sst").ToArray();
        if (ids.Length != 1 || stamps.Length != 1) return new(null, "UNAUTHORIZED");
        var index = (int)lane;
        var bound = lane == BattleAuthenticationLane.Transport ? TransportSlots + Math.Min(64, (options.MaxInitializedConnections + options.MaxPendingConnections) * 2) : 2;
        Pending entry; long id; CancellationTokenSource timeout, lifetime;
        lock (lifecycleGate)
        {
            if (stopping != 0) return new(null, "UNAVAILABLE");
            if (Interlocked.Increment(ref admitted[index]) > bound) { Interlocked.Decrement(ref admitted[index]); return new(null, "BUSY"); }
            entry = new Pending(); id = Interlocked.Increment(ref sequence);
            timeout = new CancellationTokenSource(TimeSpan.FromSeconds(DeadlineSeconds), clock.Provider);
            lifetime = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, aborted, shutdown.Token);
            pending.TryAdd(id, entry);
        }
        var token = lifetime.Token;
        var deadlineToken = timeout.Token;
        var timeoutLogged = 0;
        entry.Runner = Task.Run(async () =>
        {
            try { await Run(); } // a synchronously slow provider cannot block the response deadline
            catch (Exception)
            {
                // Observe even unexpected cleanup/logger failures without exposing exception data.
                Interlocked.Increment(ref backgroundFailures);
                entry.Completion.TrySetResult(new(null, "UNAVAILABLE"));
            }
        });
        try { return await entry.Completion.Task.WaitAsync(token); }
        catch (OperationCanceledException) when (aborted.IsCancellationRequested) { throw; }
        catch (OperationCanceledException)
        { NoteTimeout(); return new(null, "UNAVAILABLE"); }

        void NoteTimeout()
        {
            if (!aborted.IsCancellationRequested && deadlineToken.IsCancellationRequested && Interlocked.Exchange(ref timeoutLogged, 1) == 0)
                diagnostics.Record(BattleSecurityReason.AuthenticationTimeout);
        }

        async Task Run()
        {
            var acquired = false; var counted = false;
            var result = new BattleAuthenticationResult(null, "UNAVAILABLE");
            try
            {
                using var safeLogging = BattleAuthenticationLogScope.Enter();
                await slots[index].WaitAsync(token); acquired = true;
                token.ThrowIfCancellationRequested();
                Interlocked.Increment(ref active); counted = true;
                await using var scope = scopes.CreateAsyncScope();
                var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                var user = await users.FindByIdAsync(ids[0].Value);
                token.ThrowIfCancellationRequested();
                if (user is null || user.IsDeactivated || !string.Equals(await users.GetSecurityStampAsync(user), stamps[0].Value, StringComparison.Ordinal))
                    result = new(null, "UNAUTHORIZED");
                else
                {
                    var role = await users.IsInRoleAsync(user, "User");
                    token.ThrowIfCancellationRequested();
                    result = new(new(user.Id, stamps[0].Value, role), role ? null : "FORBIDDEN");
                }
            }
            catch (OperationCanceledException) { NoteTimeout(); }
            catch (Exception) { diagnostics.Record(BattleSecurityReason.DatabaseUnavailable); }
            finally
            {
                if (counted) Interlocked.Decrement(ref active);
                if (acquired) slots[index].Release();
                lifetime.Dispose(); timeout.Dispose();
                Interlocked.Decrement(ref admitted[index]);
                pending.TryRemove(id, out _);
                entry.Completion.TrySetResult(result);
                DisposeIfStopped();
            }
        }
    }
    public async ValueTask DisposeAsync()
    {
        lock (lifecycleGate) { if (stopping != 0) return; stopping = 1; }
        await shutdown.CancelAsync();
        Volatile.Write(ref cancellationFinished, 1);
        try { await Task.WhenAll(pending.Values.Select(x => x.Completion.Task)).WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (TimeoutException) { /* Late I/O stays bounded/owned until actual completion. */ }
        DisposeIfStopped();
    }
    private void DisposeIfStopped()
    {
        if (Volatile.Read(ref cancellationFinished) == 0 || !pending.IsEmpty || Interlocked.CompareExchange(ref disposed, 1, 0) != 0) return;
        foreach (var slot in slots) slot.Dispose(); shutdown.Dispose();
    }
}
