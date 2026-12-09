using CodyPlus.DAL.DTOs.CodingBattle;

namespace CodyPlus.BLL.Services.CodingBattle;

public sealed partial class BattleCoordinator
{
    private static BattleScoreDto[] Scores(Room room) => room.Scores.Select((score, index) => new BattleScoreDto("p" + (index + 1), score)).ToArray();
    private BattlePreparedQuestion[] CopyQuestions(IReadOnlyList<BattlePreparedQuestion> input)
    {
        if (input.Count != options.RoundCount) throw new InvalidOperationException("Incomplete question batch.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        string[] concepts = ["Printing", "VariablesArithmetic", "Conditions", "ForLoops", "Arrays"];
        return input.Select(q =>
        {
            if (q is null || string.IsNullOrWhiteSpace(q.QuestionId) || !ids.Add(q.QuestionId)
                || !concepts.Contains(q.Concept) || string.IsNullOrWhiteSpace(q.Prompt) || q.Prompt.Length > 400
                || string.IsNullOrWhiteSpace(q.SourceCode) || q.SourceCode.Length > 2000
                || string.IsNullOrWhiteSpace(q.Explanation) || q.Explanation.Length > 800 || q.Choices.Count != 4
                || q.Choices.Any(c => c is null || string.IsNullOrWhiteSpace(c.ChoiceId) || string.IsNullOrEmpty(c.Text) || c.Text.Length > 128)
                || q.Choices.Select(c => c.ChoiceId).Distinct(StringComparer.Ordinal).Count() != 4
                || q.Choices.Select(c => c.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').TrimEnd()).Distinct(StringComparer.Ordinal).Count() != 4
                || q.Choices.Count(c => c.ChoiceId == q.CorrectChoiceId) != 1)
                throw new InvalidOperationException("Invalid prepared question.");
            return q with { Choices = Array.AsReadOnly(q.Choices.Select(c => c with { }).ToArray()) };
        }).ToArray();
    }
    private async Task<bool> PrepareRoomAsync(Room room)
    {
        var preparationEnds = room.TransitionAt;
        var providerEnds = checked(preparationEnds - (long)(options.PreparationFinalizeReserveSeconds * clock.TimestampFrequency));
        var deadline = new CancellationTokenSource(Remaining(preparationEnds), clock);
        CancellationTokenSource? budget = null, providerDeadline = null, providerBudget = null;
        var acquired = false;
        Task<IReadOnlyList<BattlePreparedQuestion>>? providerTask = null;
        try
        {
            budget = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, room.Lifetime.Token, shutdown.Token);
            providerDeadline = new CancellationTokenSource(Remaining(providerEnds), clock);
            providerBudget = CancellationTokenSource.CreateLinkedTokenSource(providerDeadline.Token, budget.Token);
            IReadOnlyList<BattlePreparedQuestion> batch;
            try
            {
                await preparationSlots.WaitAsync(providerBudget.Token); acquired = true;
                providerBudget.Token.ThrowIfCancellationRequested();
                if (clock.GetTimestamp() >= providerEnds) throw new OperationCanceledException(providerBudget.Token);
                providerTask = preparer.PrepareAsync(new(room.Id, options.RoundCount), providerBudget.Token);
                batch = await providerTask.WaitAsync(providerBudget.Token);
                providerBudget.Token.ThrowIfCancellationRequested();
                if (clock.GetTimestamp() >= providerEnds) throw new OperationCanceledException(providerBudget.Token);
            }
            catch (OperationCanceledException) when (!budget.IsCancellationRequested
                && clock.GetTimestamp() >= providerEnds && preparer is IBattleFallbackPreparer)
            {
                // Only the provider cutoff expired. Room cancellation and the absolute 30s deadline still win.
                lock (room.Sync)
                    if (room.Phase != Phase.Preparing || room.Players.Any(p => p.Closing != 0 || p.Removed != 0) || stopping != 0) return false;
                batch = await ((IBattleFallbackPreparer)preparer).PrepareFallbackAsync(new(room.Id, options.RoundCount), budget.Token);
            }
            var questions = CopyQuestions(batch);
            var permissions = await CheckParticipants(room, budget.Token);
            lock (room.Sync)
            {
                if (stopping != 0) { CancelLocked(room, "ServerShutdown"); return false; }
                if (room.Phase != Phase.Preparing || room.Lifetime.IsCancellationRequested) return false;
                if (clock.GetTimestamp() >= preparationEnds || room.Players.Any(p => p.Closing != 0 || p.Removed != 0)
                    || permissions.Any(p => !p.AccountAvailable || !p.HasUserRole || !p.IsEligible)
                    || room.Players.Any(p => p.Ticket.ExpiresAt - clock.GetUtcNow() < TimeSpan.FromSeconds(options.RemainingGameSeconds)))
                { CancelLocked(room, "PreparationFailed"); return false; }
                room.Questions = questions; room.Phase = Phase.Countdown;
                room.TransitionAt = AfterSeconds(options.CountdownSeconds);
                room.TransitionUtc = clock.GetUtcNow().AddSeconds(options.CountdownSeconds);
                foreach (var p in room.Players) Emit(p, "CountdownStarted", new CountdownDto(room.Id, options.CountdownSeconds, Utc(room.TransitionUtc)));
                return true;
            }
        }
        finally
        {
            // Linked-source Dispose can synchronously wait for a running upstream cancellation
            // callback. Never put that wait on the path that arms public room retention.
            // Keep both the sources and acquired slot owned until the provider and cleanup finish.
            Track(async () =>
            {
                try
                {
                    try { if (providerTask is not null) await providerTask; }
                    catch (Exception) { /* observe ignored late provider failure/cancellation */ }
                    finally
                    {
                        try { providerBudget?.Dispose(); }
                        finally
                        {
                            try { providerDeadline?.Dispose(); }
                            finally { try { budget?.Dispose(); } finally { deadline.Dispose(); } }
                        }
                    }
                }
                finally { if (acquired) preparationSlots.Release(); }
            });
        }
    }
    private Round? OpenRoundLocked(Room room, int number)
    {
        if (stopping != 0) { CancelLocked(room, "ServerShutdown"); return null; }
        if (room.Lifetime.IsCancellationRequested || room.Phase is Phase.Cancelled or Phase.Finished) return null;
        if (room.Players.Any(p => p.Closing != 0 || p.Removed != 0))
        {
            if (room.Phase == Phase.Intermission) DepartLocked(room, room.Players.First(p => p.Closing != 0 || p.Removed != 0), "Disconnection");
            else CancelLocked(room, "PlayerDisconnected");
            return null;
        }
        room.Number = number; room.Phase = Phase.RoundOpen;
        var round = new Round(Guid.NewGuid(), clock.GetTimestamp(), clock.GetUtcNow(), AfterSeconds(options.RoundDurationSeconds), clock.GetUtcNow().AddSeconds(options.RoundDurationSeconds));
        room.Current = round;
        var q = room.Questions[number - 1];
        var visible = new BattleQuestionDto(q.QuestionId, q.Concept, q.Prompt, q.SourceCode, q.Choices);
        foreach (var p in room.Players) Emit(p, "RoundStarted", new RoundStartedDto(room.Id, round.Id, number,
            options.RoundCount, options.RoundDurationSeconds, Utc(round.OpenedUtc), Utc(round.DeadlineUtc), visible, Scores(room)));
        return round;
    }
    private async Task RunRoomAsync(Room room)
    {
        try
        {
            if (!await PrepareRoomAsync(room)) return;
            Pump();
            await DelayTo(room.TransitionAt, room.Lifetime.Token);
            for (var number = 1; number <= options.RoundCount; number++)
            {
                Round? round;
                lock (room.Sync) round = OpenRoundLocked(room, number);
                if (round is null) return;
                Pump();
                using (var timer = CancellationTokenSource.CreateLinkedTokenSource(room.Lifetime.Token))
                {
                    var timeout = DelayTo(round.Deadline, timer.Token);
                    await Task.WhenAny(round.Closed.Task, timeout);
                    room.Lifetime.Token.ThrowIfCancellationRequested();
                    lock (room.Sync)
                    {
                        if (room.Current == round && room.Phase == Phase.RoundOpen && clock.GetTimestamp() >= round.Deadline) CloseRoundLocked(room);
                    }
                    await round.Closed.Task.WaitAsync(room.Lifetime.Token);
                    timer.Cancel();
                    try { await timeout; } catch (OperationCanceledException) when (timer.IsCancellationRequested) { }
                }
                Pump();
                await DelayTo(room.TransitionAt, room.Lifetime.Token);
                if (number == options.RoundCount)
                {
                    lock (room.Sync) { NotifyFinishedLocked(room); }
                    ReleaseIfNotified(room); Pump();
                }
            }
        }
        catch (OperationCanceledException)
        {
            lock (room.Sync)
            {
                if (room.Terminal is null) CancelLocked(room, stopping != 0 ? "ServerShutdown" : "PreparationFailed");
            }
        }
        catch (Exception)
        {
            lock (room.Sync) { if (room.Terminal is null) CancelLocked(room, room.Phase == Phase.Preparing ? "PreparationFailed" : "ServerError"); }
        }
        finally
        {
            ReleaseIfNotified(room); Pump();
            try
            {
                if (stopping == 0) await DelayTo(room.RetainUntil, shutdown.Token);
            }
            catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { }
            finally
            {
                CancelRoom(room);
                lock (gate) { rooms.Remove(room.Id); PairLocked(); }
                lock (room.Sync) room.AcceptedAnswers.Clear();
                Pump();
                // A non-cooperative callback stays observed, but cannot extend public room retention.
                await room.CancellationDone.Task;
                room.Lifetime.Dispose();
            }
        }
    }
    private void CloseRoundLocked(Room room)
    {
        if (room.Phase != Phase.RoundOpen || room.Current is not Round round) return;
        if (round.Answers.Any(a => a is null) && clock.GetTimestamp() < round.Deadline) return;
        var q = room.Questions[room.Number - 1];
        var results = new BattleRoundPlayerResultDto[2];
        for (var i = 0; i < 2; i++)
        {
            var answer = round.Answers[i]; var correct = answer?.ChoiceId == q.CorrectChoiceId;
            var points = correct ? 1 : 0; room.Scores[i] += points;
            results[i] = new("p" + (i + 1), answer?.ChoiceId, answer is null ? "TimeOut" : correct ? "Correct" : "Incorrect", points, room.Scores[i]);
        }
        var last = room.Number == options.RoundCount;
        room.Phase = last ? Phase.Finishing : Phase.Intermission;
        room.TransitionAt = AfterSeconds(last ? options.FinalResultDelaySeconds : options.IntermissionSeconds);
        room.TransitionUtc = clock.GetUtcNow().AddSeconds(last ? options.FinalResultDelaySeconds : options.IntermissionSeconds);
        if (last) room.Terminal = new("Completed", room.Scores[0] == room.Scores[1] ? null : room.Scores[0] > room.Scores[1] ? 0 : 1, clock.GetUtcNow(), false);
        foreach (var p in room.Players) Emit(p, "RoundClosed", new RoundClosedDto(room.Id, round.Id, room.Number,
            options.RoundCount, Utc(), q.CorrectChoiceId, q.Explanation, results,
            last ? null : Utc(room.TransitionUtc), last ? Utc(room.TransitionUtc) : null));
        round.Closed.TrySetResult();
        if (last) ClearPrivateLocked(room);
    }
    private static void ClearPrivateLocked(Room room)
    { room.Questions = []; room.Current = null; }
    private void CancelLocked(Room room, string reason)
    {
        if (room.Terminal is not null) return;
        room.Phase = Phase.Cancelled; room.Terminal = new(reason, null, clock.GetUtcNow(), true); room.Notified = true; room.RetainUntil = AfterSeconds(options.FinishedRoomRetentionSeconds);
        foreach (var p in room.Players) Emit(p, "BattleCancelled", new BattleCancelledDto(room.Id, reason));
        ClearPrivateLocked(room); CancelRoom(room);
    }
    private void DepartLocked(Room room, Connection leaving, string reason)
    {
        if (room.Terminal is not null) return;
        if (room.Phase is Phase.Preparing or Phase.Countdown)
        { CancelLocked(room, reason switch { "Withdrawal" => "PlayerLeft", "AccountUnavailable" => "AccountUnavailable", "AuthenticationExpired" => "AuthenticationExpired", _ => "PlayerDisconnected" }); return; }
        if (room.Phase is Phase.RoundOpen or Phase.Intermission)
        {
            var other = 1 - Array.IndexOf(room.Players, leaving);
            if (room.Players[other].Closing != 0 || room.Players[other].Removed != 0) { CancelLocked(room, "BothDisconnected"); return; }
            room.Terminal = new(reason, other, clock.GetUtcNow(), false); room.Phase = Phase.Finished;
            NotifyFinishedLocked(room); ClearPrivateLocked(room); CancelRoom(room);
        }
    }
    private void NotifyFinishedLocked(Room room)
    {
        if (room.Notified || room.Terminal is not { Cancelled: false } terminal) return;
        room.Notified = true; room.Phase = Phase.Finished; room.RetainUntil = AfterSeconds(options.FinishedRoomRetentionSeconds);
        for (var i = 0; i < 2; i++) Emit(room.Players[i], "MatchFinished", new MatchFinishedDto(room.Id,
            terminal.Winner is null ? "Draw" : terminal.Winner == i ? "Victory" : "Defeat", terminal.Reason,
            terminal.Winner is null ? null : "p" + (terminal.Winner + 1), Scores(room), Utc(terminal.At)));
    }
    private void ReleaseIfNotified(Room room)
    {
        lock (room.Sync) { if (!room.Notified) return; }
        var idle = new List<Connection>();
        lock (gate)
        {
            foreach (var c in room.Players)
                if (c.RoomId == room.Id) { c.RoomId = null; if (c.Removed == 0 && c.Closing == 0) idle.Add(c); }
        }
        foreach (var c in idle) ArmBudget(c);
    }
    public ValueTask DisposeAsync()
    {
        lock (disposalGate) return new(disposal ??= StopAsync());
    }
    private async Task StopAsync()
    {
        Interlocked.Exchange(ref stopping, 1);
        var deadline = AfterSeconds(options.ShutdownTimeoutSeconds);
        using var waitCancellation = new CancellationTokenSource();
        var deadlineReached = DelayTo(deadline, waitCancellation.Token);
        // Domain cleanup may wait for a gate; neither it nor callbacks may extend the shutdown wait.
        Track(() =>
        {
            Room[] allRooms;
            lock (gate) allRooms = rooms.Values.ToArray();
            foreach (var room in allRooms)
            {
                lock (room.Sync)
                {
                    if (room.Phase == Phase.Finishing) { NotifyFinishedLocked(room); CancelRoom(room); }
                    else CancelLocked(room, "ServerShutdown");
                }
                ReleaseIfNotified(room);
            }
            Pump();
            return Task.CompletedTask;
        });
        foreach (var c in connections.Values) RequestClose(c, "ServerShutdown", force: true);
        DeferCancel(shutdown);
        try
        {
            while (!tasks.IsEmpty && Remaining(deadline) > TimeSpan.Zero)
            {
                var batch = Task.WhenAll(tasks.Values.ToArray());
                // Every batch shares the same absolute timer and remaining budget; no new timeout
                // can be armed late and accidentally extend shutdown after a scheduling pause.
                await Task.WhenAny(batch, deadlineReached);
                if (deadlineReached.IsCompleted) break;
            }
        }
        finally
        {
            waitCancellation.Cancel();
            try { await deadlineReached; } catch (OperationCanceledException) when (waitCancellation.IsCancellationRequested) { }
        }
        // Non-cooperative work remains tracked and observed after the bounded wait.
        if (tasks.IsEmpty) { preparationSlots.Dispose(); accessSlots.Dispose(); }
    }
}
