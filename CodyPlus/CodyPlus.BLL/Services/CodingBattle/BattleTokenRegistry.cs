using System.Security.Cryptography;
using System.Text;

namespace CodyPlus.BLL.Services.CodingBattle;

// One worker, like the in-memory coordinator. No raw JWT or transport token is retained.
// Consumed entries remain tombstones until expiry; capacity never evicts replay evidence.
public sealed class BattleTokenRegistry(TimeProvider clock)
{
    private readonly object gate = new();
    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private enum State { Issued, Negotiating, Negotiated, Connected, Burned }
    private sealed class Entry(string userId, DateTimeOffset issued, DateTimeOffset expires)
    {
        public readonly string UserId = userId;
        public readonly DateTimeOffset Issued = issued, Expires = expires;
        public State State;
        public string? ConnectionId;
        public byte[]? TransportHash;
        public Action? InvalidateConnection;
        public Action? DisconnectConnection;
        public long RequestWindow;
        public int RequestCount;
    }
    public bool TryIssue(string id, string userId, DateTimeOffset expires)
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            foreach (var key in entries.Where(x => x.Value.Expires <= now).Select(x => x.Key).ToArray()) entries.Remove(key);
            if (expires <= now || expires > now.AddSeconds(BattleTokenOptions.LifetimeSeconds)
                || entries.Count >= BattleTokenOptions.RegistryCapacity || entries.ContainsKey(id)
                || entries.Values.Count(x => x.UserId == userId && x.Issued > now.AddMinutes(-1)) >= BattleTokenOptions.TokensPerMinute)
                return false;
            entries.Add(id, new(userId, now, expires)); return true;
        }
    }
    private Entry? Get(string id, string userId) => entries.TryGetValue(id, out var entry)
        && entry.UserId == userId && entry.Expires > clock.GetUtcNow() ? entry : null;
    public bool IsKnown(string id, string userId, DateTimeOffset expires)
    { lock (gate) return Get(id, userId) is { } entry && entry.Expires == expires; }
    public bool TryReserveNegotiation(string id, string userId)
    {
        lock (gate)
        {
            if (Get(id, userId) is not { State: State.Issued } entry) return false;
            entry.State = State.Negotiating; return true;
        }
    }
    public bool IsNegotiating(string id, string userId)
    { lock (gate) return Get(id, userId) is { State: State.Negotiating }; }
    public bool CancelNegotiated(string id, string userId)
    {
        lock (gate)
        {
            if (Get(id, userId) is not { State: State.Negotiated } entry) return false;
            entry.State = State.Burned; entry.TransportHash = null; return true;
        }
    }
    public bool AdmitTransportRequest(string id, string userId)
    {
        lock (gate)
        {
            if (Get(id, userId) is not { State: State.Negotiated or State.Connected } entry) return false;
            var now = clock.GetTimestamp();
            if (clock.GetElapsedTime(entry.RequestWindow, now) >= TimeSpan.FromSeconds(10))
            { entry.RequestWindow = now; entry.RequestCount = 0; }
            return ++entry.RequestCount <= 96;
        }
    }
    public bool CompleteNegotiation(string id, string userId, string connectionId, string transportToken)
    {
        lock (gate)
        {
            if (Get(id, userId) is not { State: State.Negotiating } entry
                || string.IsNullOrEmpty(connectionId) || connectionId.Length > 128
                || string.IsNullOrEmpty(transportToken) || transportToken.Length > 256) return false;
            entry.ConnectionId = connectionId;
            entry.TransportHash = SHA256.HashData(Encoding.UTF8.GetBytes(transportToken));
            entry.State = State.Negotiated; return true;
        }
    }
    public bool AuthorizeTransport(string id, string userId, string transportToken)
    {
        if (transportToken.Length is 0 or > 256) return false;
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(transportToken));
        lock (gate) return Get(id, userId) is { State: State.Negotiated or State.Connected, TransportHash: { } hash }
            && CryptographicOperations.FixedTimeEquals(digest, hash);
    }
    public bool TryBind(string id, string userId, string connectionId)
    {
        lock (gate)
        {
            if (Get(id, userId) is not { State: State.Negotiated } entry || entry.ConnectionId != connectionId) return false;
            entry.State = State.Connected; return true;
        }
    }
    public void Burn(string id)
    { lock (gate) if (entries.TryGetValue(id, out var entry)) { entry.State = State.Burned; entry.TransportHash = null; entry.InvalidateConnection = null; entry.DisconnectConnection = null; } }
    public bool AttachInvalidation(string id, Action invalidate, Action? disconnect = null)
    {
        lock (gate)
        {
            if (!entries.TryGetValue(id, out var entry) || entry.State != State.Connected) return false;
            entry.InvalidateConnection = invalidate; entry.DisconnectConnection = disconnect; return true;
        }
    }
    public void InvalidateAccount(string id) => Terminate(id, true);
    public void Disconnect(string id) => Terminate(id, false);
    private void Terminate(string id, bool invalidAccount)
    {
        Action? abort = null;
        lock (gate)
            if (entries.TryGetValue(id, out var entry))
            {
                abort = invalidAccount ? entry.InvalidateConnection : entry.DisconnectConnection;
                entry.InvalidateConnection = null; entry.DisconnectConnection = null;
                entry.State = State.Burned; entry.TransportHash = null;
            }
        abort?.Invoke(); // never invoke coordinator/transport callbacks while holding the registry lock
    }
    public int RetainedCount { get { lock (gate) return entries.Count; } }
}
