using System.Collections.Concurrent;
using CodyPlus.BLL.Services.CodingBattle;
using CodyPlus.DAL.DTOs.CodingBattle;

internal sealed class BattleManualTime : TimeProvider
{
    private readonly object gate = new();
    private DateTimeOffset utc = new(2026, 11, 29, 10, 0, 0, TimeSpan.Zero);
    private long stamp;
    private readonly HashSet<Timer> timers = [];
    private readonly Dictionary<long, int> registrations = [];
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override DateTimeOffset GetUtcNow() { lock (gate) return utc; }
    public override long GetTimestamp() { lock (gate) return stamp; }
    public int ActiveTimers { get { lock (gate) return timers.Count; } }
    public Action? BeforeNextTimer;
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        Interlocked.Exchange(ref BeforeNextTimer, null)?.Invoke();
        var timer = new Timer(this, callback, state); timer.Change(dueTime, period); return timer;
    }
    public void Advance(TimeSpan by, bool fire = true)
    {
        if (by < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(by));
        lock (gate) { stamp += by.Ticks; utc += by; }
        BattleTestSignals.Pulse();
        if (fire) RunDue();
    }
    public void AdjustUtc(TimeSpan by) { lock (gate) utc += by; }
    public bool HasTimerDue(long at) { lock (gate) return timers.Any(t => t.Due == at); }
    public int TimerRegistrations(long at) { lock (gate) return registrations.GetValueOrDefault(at); }
    public void RunDue()
    {
        while (true)
        {
            Timer[] ready;
            lock (gate)
            {
                ready = timers.Where(t => t.Due <= stamp).ToArray();
                foreach (var timer in ready)
                {
                    if (timer.Period > 0) timer.Due += timer.Period;
                    else { timers.Remove(timer); timer.Due = long.MaxValue; }
                }
            }
            if (ready.Length == 0) break;
            foreach (var timer in ready) timer.Fire();
        }
    }
    private sealed class Timer(BattleManualTime clock, TimerCallback callback, object? state) : ITimer
    {
        public long Due = long.MaxValue, Period;
        private bool disposed;
        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (clock.gate)
            {
                if (disposed) return false;
                clock.timers.Remove(this); Period = period == Timeout.InfiniteTimeSpan ? 0 : period.Ticks;
                Due = dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : clock.stamp + dueTime.Ticks;
                if (Due != long.MaxValue) { clock.timers.Add(this); clock.registrations[Due] = clock.registrations.GetValueOrDefault(Due) + 1; }
                BattleTestSignals.Pulse(); return true;
            }
        }
        public void Fire() { lock (clock.gate) { if (disposed) return; } callback(state); }
        public void Dispose() { lock (clock.gate) { disposed = true; clock.timers.Remove(this); BattleTestSignals.Pulse(); } }
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
}
internal sealed class BattleFakeAccess : IBattleAccessChecks
{
    public readonly ConcurrentDictionary<string, BattleAccess> Users = new();
    public Func<BattleConnectionTicket, CancellationToken, Task<BattleAccess>>? Handler;
    public Task<BattleAccess> CheckAsync(BattleConnectionTicket identity, CancellationToken cancellationToken) => Handler is null
        ? Task.FromResult(Users.GetValueOrDefault(identity.UserId) ?? new(false, false, false, "")) : Handler(identity, cancellationToken);
}
internal sealed class BattleFakePreparation : IBattleQuestionPreparer
{
    public Func<BattlePreparationRequest, CancellationToken, Task<IReadOnlyList<BattlePreparedQuestion>>>? Handler;
    public int Calls;
    public Task<IReadOnlyList<BattlePreparedQuestion>> PrepareAsync(BattlePreparationRequest request, CancellationToken token)
    {
        Interlocked.Increment(ref Calls);
        return Handler is null ? Task.FromResult(Questions(request.RoundCount)) : Handler(request, token);
    }
    public static IReadOnlyList<BattlePreparedQuestion> Questions(int count) => Enumerable.Range(1, count)
        .Select(i => new BattlePreparedQuestion("question-" + i, "VariablesArithmetic", "Predict the output.",
            "#include <iostream>\nint main(){int length=6,width=4;int area=length*width;std::cout<<area;}",
            Array.AsReadOnly(new[] { new BattleChoiceDto("c1", "10"), new("c2", "64"), new("c3", "24"), new("c4", "20") }), "c3", "Six times four is twenty-four.")).ToArray();
}
internal sealed class BattleFakeSink : IBattleEventSink
{
    public readonly ConcurrentQueue<(string Connection, string Name, BattleEventEnvelope Event)> Events = new();
    public bool Refuse;
    public bool TryPublish(string connectionId, string name, BattleEventEnvelope envelope)
    { if (Refuse) return false; Events.Enqueue((connectionId, name, envelope)); BattleTestSignals.Pulse(); return true; }
    public T[] Data<T>(string connection, string name) => Events.Where(e => e.Connection == connection && e.Name == name).Select(e => (T)e.Event.Data).ToArray();
}
internal sealed class BattleFixture : IAsyncDisposable
{
    public readonly BattleManualTime Clock = new();
    public readonly BattleFakeAccess Access = new();
    public readonly BattleFakePreparation Preparation = new();
    public readonly BattleFakeSink Sink = new();
    public readonly BattleCoordinator Engine;
    public readonly BattleOptions Options;
    private readonly List<CancellationTokenSource> transports = [];
    public int Aborts;
    public bool AutoTerminate = true;
    public readonly ConcurrentDictionary<string, TaskCompletionSource> AbortSignals = new();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> transportById = new();
    private static readonly ConcurrentDictionary<BattleCoordinator, byte> active = new();
    public static void Observe(BattleCoordinator engine) => active.TryAdd(engine, 0);
    public static void Forget(BattleCoordinator engine) => active.TryRemove(engine, out _);
    public void TransportEnded(string id) => transportById[id].Cancel();
    public BattleFixture(BattleOptions? options = null)
    {
        Options = options ?? new() { Enabled = true };
        Engine = new(Options, Clock, Access, Preparation, Sink); active.TryAdd(Engine, 0);
    }
    public async Task<BattleConnectionHandle> Student(string id, bool eligible = true, string? userId = null, TimeSpan? lifetime = null)
    {
        userId ??= id; Access.Users[userId] = new(true, true, eligible, "Example " + userId);
        var handle = Connect(id, userId, lifetime);
        var result = await Engine.InitializeLobbyAsync(handle, new(Guid.NewGuid()));
        CodingBattleChecks.Check(result.Success, "isolated student initialized: " + id);
        return handle;
    }
    public BattleConnectionHandle Connect(string id, string userId, TimeSpan? lifetime = null)
    {
        var transport = new CancellationTokenSource(); transports.Add(transport);
        transportById[id] = transport; var aborted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); AbortSignals[id] = aborted;
        return Engine.RegisterConnection(new(id, userId, Clock.GetUtcNow() + (lifetime ?? TimeSpan.FromHours(1)), "fixture-stamp"),
            () => { Interlocked.Increment(ref Aborts); aborted.TrySetResult(); BattleTestSignals.Pulse(); if (AutoTerminate) transport.Cancel(); }, transport.Token)
            ?? throw new InvalidOperationException("Fixture connection admission failed.");
    }
    public async Task<Guid> Pair(BattleConnectionHandle a, BattleConnectionHandle b)
    {
        CodingBattleChecks.Check((await Engine.FindOpponentAsync(a, new(Guid.NewGuid()))).Success, "first enters queue");
        CodingBattleChecks.Check((await Engine.FindOpponentAsync(b, new(Guid.NewGuid()))).Success, "second enters queue");
        await Until(() => Sink.Data<CountdownDto>(a.ConnectionId, "CountdownStarted").Length > 0);
        var found = Sink.Data<MatchFoundDto>(a.ConnectionId, "MatchFound").Last();
        return found.RoomId;
    }
    public async Task<RoundStartedDto> Open(BattleConnectionHandle a, int number = 1)
    {
        Clock.Advance(TimeSpan.FromSeconds(number == 1 ? Options.CountdownSeconds : Options.IntermissionSeconds));
        await Until(() => Sink.Data<RoundStartedDto>(a.ConnectionId, "RoundStarted").Any(r => r.RoundNumber == number));
        return Sink.Data<RoundStartedDto>(a.ConnectionId, "RoundStarted").Last(r => r.RoundNumber == number);
    }
    public static async Task Until(Func<bool> test)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (true)
        {
            var pulse = BattleTestSignals.Next;
            if (test()) return;
            var work = active.Keys.SelectMany(BattleProbe.Work).ToArray();
            if (test()) return;
            var progress = work.Length == 0 ? pulse : Task.WhenAny(work.Append(pulse));
            try { await progress.WaitAsync(timeout.Token); }
            catch (OperationCanceledException) { throw new InvalidOperationException("Battle signalled checkpoint was not reached."); }
        }
    }
    public async ValueTask DisposeAsync()
    {
        await Engine.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        // A TimeProvider WaitAsync may resume its caller just before its own timer cleanup finishes.
        await Until(() => Clock.ActiveTimers == 0);
        foreach (var t in transports) t.Dispose();
        active.TryRemove(Engine, out _);
        CodingBattleChecks.Check(Engine.Snapshot() is { Connections: 0, QueuedStudents: 0, Rooms: 0, RunningTasks: 0, BackgroundFailures: 0 }, "fixture disposal removes all core state/tasks without background failures: " + Engine.Snapshot());
        CodingBattleChecks.Check(Clock.ActiveTimers == 0, "fixture disposal removes every manual timer");
    }
}

internal static class BattleTestSignals
{
    private static readonly object gate = new();
    private static TaskCompletionSource changed = New();
    private static TaskCompletionSource New() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    public static Task Next { get { lock (gate) return changed.Task; } }
    public static void Pulse()
    { TaskCompletionSource old; lock (gate) { old = changed; changed = New(); } old.TrySetResult(); }
}
internal sealed class BattleHeldGate : IAsyncDisposable
{
    private readonly ManualResetEventSlim release = new();
    private readonly TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task worker;
    public BattleHeldGate(object gate)
    {
        worker = Task.Factory.StartNew(() =>
        { lock (gate) { entered.TrySetResult(); release.Wait(); } }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }
    public Task Entered => entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
    public async ValueTask DisposeAsync() { release.Set(); await worker; release.Dispose(); }
}
internal static class BattleProbe
{
    public static object Field(object target, string name) => target.GetType().GetField(name,
        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)?.GetValue(target)
        ?? target.GetType().GetProperty(name)!.GetValue(target)!;
    public static object? Invoke(object target, string name, params object[] args) => target.GetType().GetMethod(name,
        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(target, args);
    public static object Connection(BattleCoordinator engine, string id) => ((System.Collections.IDictionary)Field(engine, "connections"))[id]!;
    public static object Room(BattleCoordinator engine, Guid id)
    { lock (Field(engine, "gate")) return ((System.Collections.IDictionary)Field(engine, "rooms"))[id]!; }
    public static object Gate(object room) => Field(room, "Sync");
    public static Task[] Work(BattleCoordinator engine) => ((ConcurrentDictionary<long, Task>)Field(engine, "tasks")).Values.Where(t => !t.IsCompleted).ToArray();
}
