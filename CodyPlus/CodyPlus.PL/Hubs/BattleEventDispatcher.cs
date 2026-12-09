using System.Collections.Concurrent;
using System.Threading.Channels;
using CodyPlus.BLL.Services.CodingBattle;
using CodyPlus.DAL.DTOs.CodingBattle;
using Microsoft.AspNetCore.SignalR;

namespace CodyPlus.PL.Hubs;

// TryPublish only queues. One observed sender per connection performs network I/O outside core locks.
public sealed class BattleEventDispatcher(IHubContext<CodingBattleHub> hub, BattleOptions options) : IBattleEventSink, IAsyncDisposable
{
    private sealed class Entry(int capacity, Guid generation)
    {
        public readonly Guid Generation = generation;
        public readonly Channel<(string Name, BattleEventEnvelope Envelope)> Queue = Channel.CreateBounded<(string, BattleEventEnvelope)>(
            new BoundedChannelOptions(capacity) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait, AllowSynchronousContinuations = false });
        public readonly CancellationTokenSource Lifetime = new();
        public CancellationTokenRegistration Registration;
        public Action? Failed;
        public int Failure, FailureNotified, Closing;
        public readonly TaskCompletionSource CancellationDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Worker = Task.CompletedTask;
    }
    private readonly ConcurrentDictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Entry, Task> workers = new();
    private readonly object gate = new();
    private Task? stop;
    private int stopping;
    private int backgroundFailures;
    public int ActiveConnections => entries.Count;
    public int OutstandingWorkers => workers.Count;
    public int BackgroundFailures => Volatile.Read(ref backgroundFailures);

    public bool Register(string connectionId, Guid generation, CancellationToken aborted)
    {
        if (aborted.IsCancellationRequested) return false;
        var entry = new Entry(options.OutboundQueueCapacity, generation);
        lock (gate)
        {
            if (stopping != 0 || entries.Count >= options.MaxInitializedConnections + options.MaxPendingConnections
                || !entries.TryAdd(connectionId, entry)) { entry.Lifetime.Dispose(); return false; }
            entry.Worker = Task.Run(() => DrainAsync(connectionId, entry));
            workers[entry] = entry.Worker;
            _ = entry.Worker.ContinueWith(completed =>
            {
                if (completed.Exception is not null) Interlocked.Increment(ref backgroundFailures);
                workers.TryRemove(entry, out _);
            }, CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        entry.Registration = aborted.Register(() => Close(entry));
        if (aborted.IsCancellationRequested) Close(entry);
        return true;
    }
    public void SetFailureHandler(string connectionId, Guid generation, Action failed)
    {
        if (!entries.TryGetValue(connectionId, out var entry) || entry.Generation != generation) return;
        Interlocked.Exchange(ref entry.Failed, failed);
        NotifyFailure(entry);
    }
    public bool TryPublish(string connectionId, string eventName, BattleEventEnvelope envelope)
    {
        if (!entries.TryGetValue(connectionId, out var entry) || entry.Generation != envelope.ConnectionSessionId
            || Volatile.Read(ref entry.Closing) != 0) return false;
        if (entry.Queue.Writer.TryWrite((eventName, envelope))) return true;
        Fail(entry);
        return false;
    }
    private void Close(Entry entry)
    {
        if (Interlocked.Exchange(ref entry.Closing, 1) != 0) return;
        entry.Queue.Writer.TryComplete();
        // Do not run cancellation callbacks on the coordinator's dispatch/state thread.
        _ = Task.Run(async () =>
        {
            try { await entry.Lifetime.CancelAsync(); }
            catch (Exception) { Interlocked.Exchange(ref entry.Failure, 1); NotifyFailure(entry); }
            finally { entry.CancellationDone.TrySetResult(); }
        }); // cannot fault unobserved; worker observes CancellationDone before disposing the source
    }
    private void Fail(Entry entry)
    {
        Interlocked.Exchange(ref entry.Failure, 1); NotifyFailure(entry);
        Close(entry);
    }
    private void NotifyFailure(Entry entry)
    {
        var failed = Volatile.Read(ref entry.Failed);
        if (Volatile.Read(ref entry.Failure) != 0 && failed is not null
            && Interlocked.Exchange(ref entry.FailureNotified, 1) == 0)
        { try { failed(); } catch (Exception) { Interlocked.Increment(ref backgroundFailures); } }
    }
    public void Remove(string connectionId, Guid generation)
    { if (entries.TryGetValue(connectionId, out var entry) && entry.Generation == generation) Close(entry); }
    private async Task DrainAsync(string connectionId, Entry entry)
    {
        try
        {
            await foreach (var item in entry.Queue.Reader.ReadAllAsync(entry.Lifetime.Token))
                await hub.Clients.Client(connectionId).SendCoreAsync(item.Name, [item.Envelope], entry.Lifetime.Token);
        }
        catch (OperationCanceledException) when (entry.Lifetime.IsCancellationRequested) { }
        catch (Exception) { Fail(entry); }
        finally
        {
            entry.Registration.Unregister();
            Close(entry);
            await entry.CancellationDone.Task;
            entries.TryRemove(new KeyValuePair<string, Entry>(connectionId, entry));
            while (entry.Queue.Reader.TryRead(out _)) { }
            entry.Lifetime.Dispose();
            workers.TryRemove(entry, out _);
        }
    }
    public Task StopAsync(TimeSpan remaining)
    {
        lock (gate) return stop ??= StopCoreAsync(remaining);
    }
    private async Task StopCoreAsync(TimeSpan remaining)
    {
        Interlocked.Exchange(ref stopping, 1);
        foreach (var entry in entries.Values) Close(entry);
        var pending = Task.WhenAll(workers.Values.ToArray());
        try { await pending.WaitAsync(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero); }
        catch (TimeoutException) { /* still tracked; network implementations must honor cancellation */ }
    }
    public ValueTask DisposeAsync() => new(StopAsync(TimeSpan.FromSeconds(options.ShutdownTimeoutSeconds)));
}
