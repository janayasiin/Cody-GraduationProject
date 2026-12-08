using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using CodyPlus.DAL.DTOs.CodingBattle;

namespace CodyPlus.BLL.Services.CodingBattle;

public sealed partial class BattleCoordinator : IAsyncDisposable
{
    private readonly BattleOptions options;
    private readonly TimeProvider clock;
    private readonly IBattleAccessChecks access;
    private readonly IBattleQuestionPreparer preparer;
    private readonly IBattleEventSink sink;
    private readonly IBattleAvailability? availability;
    private readonly object gate = new(); // ownership, queue and room registry only
    private readonly ConcurrentDictionary<string, Connection> connections = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Connection> owners = new(StringComparer.Ordinal);
    private readonly LinkedList<Connection> queue = new();
    private readonly Dictionary<Guid, Room> rooms = [];
    private readonly ConcurrentQueue<Room> starts = new();
    private readonly ConcurrentDictionary<long, Task> tasks = new();
    private readonly CancellationTokenSource shutdown = new();
    private readonly SemaphoreSlim preparationSlots, accessSlots;
    private long taskId;
    private int stopping, failures;
    private Task? disposal;
    private readonly object disposalGate = new();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public BattleCoordinator(BattleOptions options, TimeProvider clock, IBattleAccessChecks access,
        IBattleQuestionPreparer preparer, IBattleEventSink sink, IBattleAvailability? availability = null)
    {
        ArgumentNullException.ThrowIfNull(options); options.Validate();
        this.options = options with { }; this.clock = clock; this.access = access; this.preparer = preparer; this.sink = sink;
        this.availability = availability;
        preparationSlots = new(options.MaxConcurrentPreparations);
        accessSlots = new(options.MaxInitializedConnections + options.MaxPendingConnections);
    }
    private sealed class Connection
    {
        public Connection(BattleConnectionTicket ticket, Action abort, CancellationToken transportAborted, long initializeBy)
        { InitializeBy = initializeBy; Ticket = ticket; Abort = abort; TransportAborted = transportAborted; Token = Lifetime.Token; InitToken = InitTimer.Token; }
        public readonly long InitializeBy;
        public readonly BattleConnectionTicket Ticket;
        public readonly Guid Generation = Guid.NewGuid();
        public readonly Action Abort;
        public readonly CancellationToken TransportAborted, Token, InitToken;
        public readonly object Sync = new(), Dispatch = new(), Control = new();
        public readonly CancellationTokenSource Lifetime = new(), InitTimer = new();
        public CancellationTokenSource? BudgetTimer;
        public CancellationTokenRegistration TransportRegistration;
        public readonly Queue<(string Name, BattleEventEnvelope Envelope)> Outbox = new();
        public readonly Dictionary<Guid, Receipt> Receipts = [];
        public Receipt? CancelReceipt, LeaveReceipt;
        public readonly Window NormalWindow = new(), ControlWindow = new(), ChatWindow = new();
        public long Sequence;
        public bool Initialized;
        public string Name = "";
        public Guid? QueueId, RoomId;
        public int Busy, Closing, CloseStarted, AbortRequested, RemovalStarted, Removed, TerminationObserved;
        public CloseIntent? Close;
        public readonly TaskCompletionSource ForceAbort = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource RemovalDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public BattleConnectionHandle Handle => new(Ticket.ConnectionId, Generation);
    }
    private sealed record CloseIntent(string Reason, bool Graceful, long AbortAt, DateTimeOffset AbortUtc);
    private sealed record Receipt(Guid Id, string Method, string Payload, long Created, object? Reply);
    private sealed class Window { public bool Started; public long Start; public int Count; }
    private enum Phase { Preparing, Countdown, RoundOpen, Intermission, Finishing, Finished, Cancelled }
    private sealed class Room(Connection first, Connection second, BattleOptions settings)
    {
        public readonly Guid Id = Guid.NewGuid();
        public readonly object Sync = new();
        public readonly Connection[] Players = [first, second];
        public readonly Guid[] Searches = [first.QueueId!.Value, second.QueueId!.Value];
        public readonly BattleOptions Settings = settings;
        public readonly CancellationTokenSource Lifetime = new();
        public Phase Phase = Phase.Preparing;
        public BattlePreparedQuestion[] Questions = [];
        public Round? Current;
        public readonly Dictionary<(Guid RoundId, int Player), AnswerReceiptDto> AcceptedAnswers = [];
        public int CancellationStarted;
        public readonly TaskCompletionSource CancellationDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly int[] Scores = [0, 0];
        public int Number;
        public long TransitionAt;
        public DateTimeOffset TransitionUtc;
        public Terminal? Terminal;
        public bool Notified;
        public long RetainUntil;
    }
    private sealed class Round(Guid id, long opened, DateTimeOffset utc, long deadline, DateTimeOffset deadlineUtc)
    {
        public readonly Guid Id = id;
        public readonly long Opened = opened, Deadline = deadline;
        public readonly DateTimeOffset OpenedUtc = utc, DeadlineUtc = deadlineUtc;
        public readonly AnswerReceiptDto?[] Answers = new AnswerReceiptDto?[2];
        public readonly TaskCompletionSource Closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private sealed record Terminal(string Reason, int? Winner, DateTimeOffset At, bool Cancelled);
    private string Utc(DateTimeOffset? value = null) => (value ?? clock.GetUtcNow()).UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
    private long AfterSeconds(int seconds) => checked(clock.GetTimestamp() + (long)(seconds * clock.TimestampFrequency));
    private TimeSpan Remaining(long timestamp)
    { var now = clock.GetTimestamp(); return timestamp <= now ? TimeSpan.Zero : clock.GetElapsedTime(now, timestamp); }
    private async Task DelayTo(long timestamp, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var before = clock.GetTimestamp();
            if (before >= timestamp) return;
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
            var delay = Task.Delay(clock.GetElapsedTime(before, timestamp), clock, attempt.Token);
            var armed = clock.GetTimestamp();
            // A clock advance/scheduling pause between calculation and timer registration must
            // not add that interval to an absolute deadline. Task.Delay resolution is milliseconds.
            if (armed < timestamp && clock.GetElapsedTime(before, armed) < TimeSpan.FromMilliseconds(1))
                await delay;
            else
            {
                attempt.Cancel();
                try { await delay; } catch (OperationCanceledException) when (attempt.IsCancellationRequested) { }
            }
        }
    }
    private BattleReply<T> Ok<T>(Guid id, T data) where T : class => new(id, true, data, null, Utc());
    private BattleReply<T> Fail<T>(Guid id, string code, int? retry = null) where T : class => new(id, false, null,
        new(code, "The Battle operation could not be completed.", retry), Utc());

    public BattleConnectionHandle? RegisterConnection(BattleConnectionTicket ticket, Action abortConnection, CancellationToken transportAborted)
    {
        ArgumentNullException.ThrowIfNull(ticket); ArgumentNullException.ThrowIfNull(abortConnection);
        ArgumentException.ThrowIfNullOrWhiteSpace(ticket.ConnectionId); ArgumentException.ThrowIfNullOrWhiteSpace(ticket.UserId);
        ArgumentException.ThrowIfNullOrWhiteSpace(ticket.SecurityStamp);
        if (ticket.ConnectionId.Length > 128 || ticket.UserId.Length > 450 || ticket.SecurityStamp.Length > 1024) throw new ArgumentException("Invalid trusted connection identity.");
        if (transportAborted.IsCancellationRequested || ticket.ExpiresAt <= clock.GetUtcNow()) return null;
        var c = new Connection(ticket, abortConnection, transportAborted, AfterSeconds(options.InitializationTimeoutSeconds));
        lock (gate)
        {
            if (stopping != 0 || connections.ContainsKey(ticket.ConnectionId)
                || connections.Values.Count(x => !x.Initialized) >= options.MaxPendingConnections
                || connections.Count >= options.MaxPendingConnections + options.MaxInitializedConnections) return null;
            connections.TryAdd(ticket.ConnectionId, c);
        }
        c.TransportRegistration = transportAborted.Register(() =>
        { RequestClose(c, "Disconnection", force: true); ScheduleRemoval(c); });
        Track(async () =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(c.InitToken, c.Token, shutdown.Token);
            await DelayTo(c.InitializeBy, linked.Token);
            lock (gate)
                if (!c.Initialized && clock.GetTimestamp() >= c.InitializeBy) RequestClose(c, "Disconnection", force: true);
        });
        Track(async () =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(c.Token, shutdown.Token);
            await Task.Delay(ticket.ExpiresAt - clock.GetUtcNow() > TimeSpan.Zero ? ticket.ExpiresAt - clock.GetUtcNow() : TimeSpan.Zero, clock, linked.Token);
            RequestClose(c, "AuthenticationExpired", force: true);
        });
        return c.Handle;
    }
    private Connection? Get(BattleConnectionHandle h, bool allowClosing = false)
    {
        return connections.TryGetValue(h.ConnectionId, out var c) && c.Generation == h.Generation
            && c.Removed == 0 && (allowClosing || c.Closing == 0) ? c : null;
    }
    public Task DisconnectAsync(BattleConnectionHandle h)
    {
        var c = Get(h, true); if (c is not null) { Interlocked.Exchange(ref c.TerminationObserved, 1); RequestClose(c, "Disconnection", force: true); return ScheduleRemoval(c); }
        return Task.CompletedTask;
    }
    public BattleCoreSnapshot Snapshot()
    {
        lock (gate) return new(connections.Count, connections.Values.Count(c => c.Initialized), queue.Count, rooms.Count, tasks.Count, failures);
    }
    private void Track(Func<Task> work)
    {
        var id = Interlocked.Increment(ref taskId);
        var task = Task.Run(async () =>
        {
            try { await work(); }
            catch (OperationCanceledException) { /* lifecycle cancellation is observed, never resurrected */ }
            catch (Exception) { Interlocked.Increment(ref failures); }
        });
        tasks[id] = task;
        _ = task.ContinueWith(_ => tasks.TryRemove(id, out var ignored), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
    private sealed class AccessCapacityException : Exception { }
    private Task<BattleAccess> StartAccess(BattleConnectionTicket identity, CancellationToken token)
    {
        // A non-cooperative cancelled checker retains its global slot until it actually stops.
        // Repeated connection churn therefore cannot create unbounded abandoned work.
        if (!accessSlots.Wait(0)) throw new AccessCapacityException();
        Task<BattleAccess> pending;
        try { pending = access.CheckAsync(identity, token); }
        catch { accessSlots.Release(); throw; }
        async Task<BattleAccess> Complete()
        { try { return await pending; } finally { accessSlots.Release(); } }
        var observed = Complete();
        Track(async () => { try { await observed; } catch (Exception) { /* caller receives a safe domain error */ } });
        return observed;
    }
    private async Task<BattleAccess[]> CheckParticipants(Room room, CancellationToken token)
    {
        var result = new BattleAccess[2];
        for (var i = 0; i < 2; i++) result[i] = await StartAccess(room.Players[i].Ticket, token).WaitAsync(token);
        return result;
    }
    private bool Permit(Window window, int limit, int seconds)
    {
        var now = clock.GetTimestamp();
        if (!window.Started || clock.GetElapsedTime(window.Start, now) >= TimeSpan.FromSeconds(seconds))
        { window.Started = true; window.Start = now; window.Count = 0; }
        return ++window.Count <= limit;
    }
    private void Emit(Connection c, string name, object data)
    {
        lock (c.Sync)
        {
            if (!c.Initialized || c.Removed != 0) return;
            if (c.Outbox.Count >= options.OutboundQueueCapacity)
            { RequestClose(c, "Disconnection", force: true); return; }
            c.Outbox.Enqueue((name, new(c.Generation, ++c.Sequence, Utc(), data)));
        }
    }
    private void Pump()
    {
        while (starts.TryDequeue(out var room)) Track(() => RunRoomAsync(room));
        Connection[] all; lock (gate) all = connections.Values.ToArray();
        foreach (var c in all)
        {
            bool failed = false;
            lock (c.Dispatch)
            {
                while (true)
                {
                    (string Name, BattleEventEnvelope Envelope) e;
                    lock (c.Sync) { if (c.Outbox.Count == 0) break; e = c.Outbox.Dequeue(); }
                    try { if (!sink.TryPublish(c.Ticket.ConnectionId, e.Name, e.Envelope)) { failed = true; break; } }
                    catch (Exception) { failed = true; break; }
                }
            }
            if (failed) RequestClose(c, "Disconnection", force: true);
        }
    }
    // Select intent before publishing Closing. Competing paths cannot rewrite its reason.
    private CloseIntent SelectClose(Connection c, string reason, bool graceful)
    {
        var selected = new CloseIntent(reason, graceful,
            AfterSeconds(graceful ? options.GracefulSessionCloseSeconds : 0),
            clock.GetUtcNow().AddSeconds(graceful ? options.GracefulSessionCloseSeconds : 0));
        selected = Interlocked.CompareExchange(ref c.Close, selected, null) ?? selected;
        Interlocked.Exchange(ref c.Closing, 1);
        return selected;
    }
    private void RequestClose(Connection c, string reason, bool graceful = false, bool force = false)
    {
        var intent = SelectClose(c, reason, graceful);
        if (force) c.ForceAbort.TrySetResult();
        if (Interlocked.CompareExchange(ref c.CloseStarted, 1, 0) != 0) return;
        Track(() => TerminateTransportAsync(c, intent));
        Track(() => CloseConnectionAsync(c, intent));
    }
    private async Task TerminateTransportAsync(Connection c, CloseIntent intent)
    {
        // No state gate, cancellation callback or event delivery precedes Abort on this path.
        using var timer = new CancellationTokenSource();
        var deadline = DelayTo(intent.AbortAt, timer.Token);
        await Task.WhenAny(deadline, c.ForceAbort.Task);
        timer.Cancel();
        try { await deadline; } catch (OperationCanceledException) when (timer.IsCancellationRequested) { }
        if (Interlocked.Exchange(ref c.AbortRequested, 1) == 0)
        { try { c.Abort(); } catch (Exception) { Interlocked.Increment(ref failures); } }
        if (c.TransportAborted.IsCancellationRequested || c.TerminationObserved != 0) _ = ScheduleRemoval(c);
    }
    private Task CloseConnectionAsync(Connection c, CloseIntent intent)
    {
        Room? room;
        lock (gate)
        {
            RemoveSearchLocked(c, intent.Reason switch { "AuthenticationExpired" => "TokenExpiring", "AccountUnavailable" => "AccountUnavailable", "ServerShutdown" => "ServerShutdown", _ => "PlayerDisconnected" });
            room = c.RoomId is Guid id && rooms.TryGetValue(id, out var r) ? r : null;
        }
        if (room is not null)
        {
            lock (room.Sync)
            {
                if (stopping != 0) CancelLocked(room, "ServerShutdown");
                else DepartLocked(room, c, intent.Reason);
            }
            ReleaseIfNotified(room);
        }
        if (intent.Graceful && !c.TransportAborted.IsCancellationRequested && stopping == 0 && !c.ForceAbort.Task.IsCompleted)
            Emit(c, "SessionEnding", new SessionEndingDto(intent.Reason == "AccountUnavailable" ? "AccountUnavailable" : "TokenExpiring",
                "The Battle connection is ending.", Utc(intent.AbortUtc)));
        Pump();
        return Task.CompletedTask;
    }
    private Task ScheduleRemoval(Connection c)
    {
        if (Interlocked.Exchange(ref c.RemovalStarted, 1) == 0)
            Track(() => { try { RemoveConnection(c); } finally { c.RemovalDone.TrySetResult(); } return Task.CompletedTask; });
        return c.RemovalDone.Task;
    }
    private void DeferCancel(CancellationTokenSource? source)
    {
        if (source is null) return;
        Track(() => { try { source.Cancel(); } catch (ObjectDisposedException) { /* already completed */ } return Task.CompletedTask; });
    }
    private void CancelRoom(Room room)
    {
        if (Interlocked.Exchange(ref room.CancellationStarted, 1) != 0) return;
        Track(() =>
        {
            try { room.Lifetime.Cancel(); }
            finally { room.CancellationDone.TrySetResult(); }
            return Task.CompletedTask;
        });
    }
    private void RemoveConnection(Connection c)
    {
        if (Interlocked.Exchange(ref c.Removed, 1) != 0) return;
        CancellationTokenSource? budget;
        lock (gate)
        {
            if (connections.GetValueOrDefault(c.Ticket.ConnectionId) == c) connections.TryRemove(c.Ticket.ConnectionId, out _);
            if (owners.GetValueOrDefault(c.Ticket.UserId) == c) owners.Remove(c.Ticket.UserId);
            queue.Remove(c); c.QueueId = null; budget = c.BudgetTimer; c.BudgetTimer = null;
        }
        DeferCancel(budget);
        c.Lifetime.Cancel(); c.InitTimer.Cancel();
        c.TransportRegistration.Unregister();
        c.Lifetime.Dispose(); c.InitTimer.Dispose();
        lock (c.Sync) { c.Outbox.Clear(); c.Receipts.Clear(); c.CancelReceipt = c.LeaveReceipt = null; }
    }
    private void ArmBudget(Connection c)
    {
        var timer = new CancellationTokenSource();
        lock (gate)
        {
            DeferCancel(c.BudgetTimer); c.BudgetTimer = timer;
            if (c.Removed != 0 || c.Closing != 0 || c.RoomId is not null) { c.BudgetTimer = null; timer.Dispose(); return; }
        }
        Track(async () =>
        {
            try
            {
                using (var linked = CancellationTokenSource.CreateLinkedTokenSource(timer.Token, c.Token, shutdown.Token))
                {
                    var due = c.Ticket.ExpiresAt - TimeSpan.FromSeconds(options.RequiredTokenSeconds) - clock.GetUtcNow();
                    await Task.Delay(due > TimeSpan.Zero ? due : TimeSpan.Zero, clock, linked.Token);
                    lock (gate)
                    {
                        if (c.RoomId is not null || c.Removed != 0 || c.BudgetTimer != timer) return;
                        // Select the complete intent atomically with exclusion from pairing.
                        SelectClose(c, "AuthenticationExpired", true);
                    }
                    RequestClose(c, "AuthenticationExpired", true);
                }
            }
            finally { lock (gate) { if (c.BudgetTimer == timer) c.BudgetTimer = null; } timer.Dispose(); }
        });
    }
}

