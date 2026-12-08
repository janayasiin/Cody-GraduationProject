using Microsoft.Extensions.Logging;

namespace CodyPlus.BLL.Services.CodingBattle;

public enum BattleSecurityReason
{
    AuthenticationTimeout, DatabaseUnavailable, NegotiationCancelled, NegotiationEndpointFailed,
    NegotiationShapeInvalid, NegotiationBindingFailed, NegotiationOversized, NegotiationIoFailed, NegotiationFailed
}

// A fixed set of counters and at most sixteen sanitized log records per ten seconds.
public sealed class BattleSecurityDiagnostics(BattleAuthenticationClock clock, ILogger<BattleSecurityDiagnostics> logger)
{
    private readonly long[] counts = new long[Enum.GetValues<BattleSecurityReason>().Length];
    private readonly object gate = new();
    private long window = clock.Provider.GetTimestamp();
    private int logged;
    public void Record(BattleSecurityReason reason)
    {
        Interlocked.Increment(ref counts[(int)reason]);
        lock (gate)
        {
            var now = clock.Provider.GetTimestamp();
            if (clock.Provider.GetElapsedTime(window, now) >= TimeSpan.FromSeconds(10)) { window = now; logged = 0; }
            if (logged >= 16) return;
            logged++;
        }
        logger.LogWarning("Coding Battle security: {Reason}", reason.ToString());
    }
    public long Count(BattleSecurityReason reason) => Interlocked.Read(ref counts[(int)reason]);
}
