using System.Text.Json;
using CodyPlus.DAL.DTOs.CodingBattle;

namespace CodyPlus.BLL.Services.CodingBattle;

public sealed partial class BattleCoordinator
{
    private async Task<BattleReply<T>> Ordinary<T>(BattleConnectionHandle handle, Guid id, string method, object request,
        Func<Connection, BattleAccess, BattleReply<T>> operation, bool needsInitialization = true,
        CancellationToken cancellationToken = default) where T : class
    {
        var c = Get(handle);
        if (id == Guid.Empty || request is SubmitAnswerRequest answer && (answer.RoomId == Guid.Empty || answer.RoundId == Guid.Empty || string.IsNullOrWhiteSpace(answer.ChoiceId) || answer.ChoiceId.Length > 128)) return Fail<T>(id, "INVALID_REQUEST");
        if (c is null) return Fail<T>(id, "SESSION_EXPIRED");
        if (request is SendChatRequest chat)
        {
            if (chat.RoomId == Guid.Empty) return Fail<T>(id, "INVALID_REQUEST");
            if (string.IsNullOrWhiteSpace(chat.Text)) return Fail<T>(id, "CHAT_EMPTY");
            if (chat.Text.Length > options.ChatMaxCharacters) return Fail<T>(id, "CHAT_TOO_LONG");
        }
        if (c.Ticket.ExpiresAt <= clock.GetUtcNow()) { RequestClose(c, "AuthenticationExpired"); return Fail<T>(id, "SESSION_EXPIRED"); }
        if (!options.Enabled || stopping != 0 || availability?.IsAvailable == false) return Fail<T>(id, "BATTLE_UNAVAILABLE");
        if (!needsInitialization && !c.Initialized && clock.GetTimestamp() >= c.InitializeBy)
        { RequestClose(c, "Disconnection", force: true); return Fail<T>(id, "SESSION_EXPIRED"); }
        if (needsInitialization && !c.Initialized) return Fail<T>(id, "LOBBY_NOT_INITIALIZED");
        lock (c.Sync) if (!Permit(c.NormalWindow, options.InvocationsPerWindow, options.InvocationWindowSeconds))
            return Fail<T>(id, "RATE_LIMITED", options.InvocationWindowSeconds * 1000);
        if (Interlocked.CompareExchange(ref c.Busy, 1, 0) != 0) return Fail<T>(id, "SERVER_BUSY");
        Task<BattleAccess>? accessTask = null;
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, c.Token);
            accessTask = StartAccess(c.Ticket, linked.Token);
            var permission = await accessTask.WaitAsync(linked.Token);
            cancellationToken.ThrowIfCancellationRequested();
            if (Get(handle) != c || c.Ticket.ExpiresAt <= clock.GetUtcNow()) { RequestClose(c, "AuthenticationExpired"); return Fail<T>(id, "SESSION_EXPIRED"); }
            if (!permission.AccountAvailable || !permission.HasUserRole || string.IsNullOrWhiteSpace(permission.StudentName) || permission.StudentName.Length > 100)
            { RequestClose(c, "AccountUnavailable", true); return Fail<T>(id, "ACCOUNT_UNAVAILABLE"); }
            var payload = JsonSerializer.Serialize(request, Json);
            lock (c.Sync)
            {
                foreach (var expired in c.Receipts.Where(e => clock.GetElapsedTime(e.Value.Created, clock.GetTimestamp())
                    >= TimeSpan.FromSeconds(options.RequestCacheSeconds)).Select(e => e.Key).ToArray()) c.Receipts.Remove(expired);
                var retained = c.Receipts.GetValueOrDefault(id) ?? (c.CancelReceipt?.Id == id ? c.CancelReceipt : c.LeaveReceipt?.Id == id ? c.LeaveReceipt : null);
                if (retained is not null)
                    return retained.Method == method && retained.Payload == payload && retained.Reply is BattleReply<T> saved
                        ? saved : Fail<T>(id, "REQUEST_ID_CONFLICT");
                if (c.Receipts.Count >= options.RequestCacheCapacity) return Fail<T>(id, "SERVER_BUSY");
                c.Receipts.Add(id, new(id, method, payload, clock.GetTimestamp(), null));
            }
            var reply = operation(c, permission);
            lock (c.Sync)
            {
                if (c.Removed == 0 && c.Receipts.TryGetValue(id, out var reserved)) c.Receipts[id] = reserved with { Reply = reply };
            }
            return reply;
        }
        catch (AccessCapacityException) { return Fail<T>(id, "SERVER_BUSY"); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && c.Token.IsCancellationRequested)
        { return Fail<T>(id, "SESSION_EXPIRED"); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            var failed = Fail<T>(id, "INTERNAL_ERROR");
            lock (c.Sync) if (c.Receipts.TryGetValue(id, out var reserved)) c.Receipts[id] = reserved with { Reply = failed };
            return failed;
        }
        finally
        {
            if (accessTask is { IsCompleted: false } late)
                Track(async () => { try { await late; } catch (Exception) { /* observed late access failure */ } finally { Interlocked.Exchange(ref c.Busy, 0); Pump(); } });
            else Interlocked.Exchange(ref c.Busy, 0);
            Pump();
        }
    }
    public Task<BattleReply<BattleLobbyDto>> InitializeLobbyAsync(BattleConnectionHandle handle, InitializeLobbyRequest request, CancellationToken ct = default)
        => Ordinary(handle, request.RequestId, "InitializeLobby", request, (c, permission) =>
        {
            lock (gate)
            {
                if (c.Closing != 0 || c.Removed != 0) return Fail<BattleLobbyDto>(request.RequestId, "SESSION_EXPIRED");
                if (!c.Initialized && clock.GetTimestamp() >= c.InitializeBy)
                { RequestClose(c, "Disconnection", force: true); return Fail<BattleLobbyDto>(request.RequestId, "SESSION_EXPIRED"); }
                if (owners.TryGetValue(c.Ticket.UserId, out var owner) && owner != c) return Fail<BattleLobbyDto>(request.RequestId, "CONNECTION_IN_USE");
                if (!c.Initialized && connections.Values.Count(x => x.Initialized) >= options.MaxInitializedConnections)
                    return Fail<BattleLobbyDto>(request.RequestId, "ARENA_FULL");
                c.Initialized = true; c.Name = permission.StudentName; owners[c.Ticket.UserId] = c;
            }
            DeferCancel(c.InitTimer);
            ArmBudget(c);
            return Ok(request.RequestId, new BattleLobbyDto(c.Generation, permission.IsEligible, c.Name, options.Settings));
        }, false, ct);
    public Task<BattleReply<QueueAdmissionDto>> FindOpponentAsync(BattleConnectionHandle handle, FindOpponentRequest request, CancellationToken ct = default)
        => Ordinary(handle, request.RequestId, "FindOpponent", request, (c, permission) =>
        {
            if (!permission.IsEligible) return Fail<QueueAdmissionDto>(request.RequestId, "NOT_ELIGIBLE");
            lock (gate)
            {
                if (c.Closing != 0 || c.Removed != 0) return Fail<QueueAdmissionDto>(request.RequestId, "SESSION_EXPIRED");
                if (c.RoomId is not null) return Fail<QueueAdmissionDto>(request.RequestId, "ALREADY_IN_MATCH");
                if (c.QueueId is Guid existing) return Ok(request.RequestId, new QueueAdmissionDto(existing));
                if (c.Ticket.ExpiresAt - clock.GetUtcNow() < TimeSpan.FromSeconds(options.RequiredTokenSeconds))
                    return Fail<QueueAdmissionDto>(request.RequestId, "TOKEN_EXPIRING");
                if (queue.Count >= options.MaxQueuedStudents) return Fail<QueueAdmissionDto>(request.RequestId, "QUEUE_FULL");
                c.Name = permission.StudentName; c.QueueId = Guid.NewGuid(); queue.AddLast(c);
                var result = new QueueAdmissionDto(c.QueueId.Value);
                Emit(c, "QueueStateChanged", new QueueStateDto(c.QueueId.Value, "Searching", null));
                PairLocked(); return Ok(request.RequestId, result);
            }
        }, true, ct);
    private void PairLocked()
    {
        if (stopping != 0) return;
        foreach (var c in queue.ToArray())
            if (c.Closing != 0 || c.Removed != 0 || c.Ticket.ExpiresAt - clock.GetUtcNow() < TimeSpan.FromSeconds(options.RequiredTokenSeconds))
            { RemoveSearchLocked(c, "TokenExpiring"); if (c.Closing == 0) RequestClose(c, "AuthenticationExpired", true); }
        while (queue.Count >= 2 && rooms.Count < options.MaxConcurrentRooms)
        {
            var first = queue.First!.Value; var second = queue.First.Next!.Value;
            if (first.Ticket.UserId == second.Ticket.UserId) throw new InvalidOperationException("Duplicate Battle ownership.");
            var room = new Room(first, second, options); rooms.Add(room.Id, room);
            var people = room.Players.Select((p, i) => new BattlePlayerDto("p" + (i + 1), p.Name)).ToArray();
            foreach (var (player, index) in room.Players.Select((p, i) => (p, i)))
            {
                queue.Remove(player); player.RoomId = room.Id; DeferCancel(player.BudgetTimer);
                Emit(player, "MatchFound", new MatchFoundDto(player.QueueId!.Value, room.Id, "p" + (index + 1), people, options.Settings, Scores(room)));
                player.QueueId = null;
                Emit(player, "BattlePreparing", new BattlePreparingDto(room.Id, Utc(clock.GetUtcNow().AddSeconds(options.PreparationTimeoutSeconds))));
            }
            room.TransitionAt = AfterSeconds(options.PreparationTimeoutSeconds);
            starts.Enqueue(room);
        }
    }
    private void RemoveSearchLocked(Connection c, string? reason)
    {
        if (c.QueueId is not Guid id) return;
        queue.Remove(c); c.QueueId = null;
        Emit(c, "QueueStateChanged", new QueueStateDto(id, reason is null ? "Cancelled" : "Removed", reason));
    }
    private BattleReply<T> Control<T>(BattleConnectionHandle handle, Guid id, string method, object request,
        Func<Connection, object?, BattleReply<T>> operation) where T : class
    {
        var c = Get(handle, true);
        if (id == Guid.Empty) return Fail<T>(id, "INVALID_REQUEST");
        if (c is null) return Fail<T>(id, "SESSION_EXPIRED");
        if (!c.Initialized) return Fail<T>(id, "LOBBY_NOT_INITIALIZED");
        if (!Monitor.TryEnter(c.Control, options.ControlGateTimeoutMilliseconds))
        { RequestClose(c, "Disconnection", force: true); return Fail<T>(id, "SESSION_EXPIRED"); }
        try
        {
            var payload = JsonSerializer.Serialize(request, Json);
            object? previous;
            lock (c.Sync)
            {
                if (!Permit(c.ControlWindow, options.ControlOperationsPerWindow, options.ControlWindowSeconds))
                { RequestClose(c, "Disconnection", force: true); return Fail<T>(id, "SESSION_EXPIRED"); }
                var retained = c.Receipts.GetValueOrDefault(id) ?? (c.CancelReceipt?.Id == id ? c.CancelReceipt : c.LeaveReceipt?.Id == id ? c.LeaveReceipt : null);
                if (retained is not null)
                    return retained.Method == method && retained.Payload == payload && retained.Reply is BattleReply<T> saved
                        ? saved : Fail<T>(id, "REQUEST_ID_CONFLICT");
                // Reserve the fixed slot before changing domain state, so a concurrent ordinary
                // operation cannot bind the same request ID to a different method.
                previous = method == "CancelSearch" ? c.CancelReceipt?.Reply : c.LeaveReceipt?.Reply;
                var pending = new Receipt(id, method, payload, clock.GetTimestamp(), null);
                if (method == "CancelSearch") c.CancelReceipt = pending; else c.LeaveReceipt = pending;
            }
            var result = operation(c, previous);
            lock (c.Sync)
            {
                var receipt = new Receipt(id, method, payload, clock.GetTimestamp(), result);
                if (method == "CancelSearch") c.CancelReceipt = receipt; else c.LeaveReceipt = receipt;
            }
            return result;
        }
        finally { Monitor.Exit(c.Control); Pump(); }
    }
    public Task<BattleReply<QueueCancellationDto>> CancelSearchAsync(BattleConnectionHandle handle, CancelSearchRequest request)
        => Task.FromResult(Control(handle, request.RequestId, "CancelSearch", request, (c, previous) =>
        {
            if (request.QueueEntryId == Guid.Empty) return Fail<QueueCancellationDto>(request.RequestId, "INVALID_REQUEST");
            if (!Monitor.TryEnter(gate, options.ControlGateTimeoutMilliseconds))
            { RequestClose(c, "Disconnection", force: true); return Fail<QueueCancellationDto>(request.RequestId, "SESSION_EXPIRED"); }
            try
            {
                if (previous is BattleReply<QueueCancellationDto> { Success: true, Data: not null } cancelled
                    && cancelled.Data.QueueEntryId == request.QueueEntryId)
                    return Ok(request.RequestId, new QueueCancellationDto(request.QueueEntryId));
                if (c.QueueId == request.QueueEntryId)
                { RemoveSearchLocked(c, null); return Ok(request.RequestId, new QueueCancellationDto(request.QueueEntryId)); }
                if (c.RoomId is Guid roomId && rooms.TryGetValue(roomId, out var r) && r.Searches.Contains(request.QueueEntryId))
                    return Fail<QueueCancellationDto>(request.RequestId, "SEARCH_ALREADY_MATCHED");
                return Fail<QueueCancellationDto>(request.RequestId, "SEARCH_NOT_FOUND");
            }
            finally { Monitor.Exit(gate); }
        }));
    public Task<BattleReply<LeaveBattleReceiptDto>> LeaveBattleAsync(BattleConnectionHandle handle, LeaveBattleRequest request)
        => Task.FromResult(Control(handle, request.RequestId, "LeaveBattle", request, (c, _) =>
        {
            if (request.RoomId == Guid.Empty) return Fail<LeaveBattleReceiptDto>(request.RequestId, "INVALID_REQUEST");
            Room? room;
            if (!Monitor.TryEnter(gate, options.ControlGateTimeoutMilliseconds))
            { RequestClose(c, "Disconnection", force: true); return Fail<LeaveBattleReceiptDto>(request.RequestId, "SESSION_EXPIRED"); }
            try { room = rooms.GetValueOrDefault(request.RoomId); } finally { Monitor.Exit(gate); }
            if (room is null || !room.Players.Contains(c)) return Fail<LeaveBattleReceiptDto>(request.RequestId, "MATCH_NOT_FOUND");
            if (!Monitor.TryEnter(room.Sync, options.ControlGateTimeoutMilliseconds))
            { RequestClose(c, "Disconnection", force: true); return Fail<LeaveBattleReceiptDto>(request.RequestId, "SESSION_EXPIRED"); }
            string outcome;
            try
            {
                outcome = room.Phase is Phase.Preparing or Phase.Countdown ? "Cancelled"
                    : room.Phase is Phase.RoundOpen or Phase.Intermission ? "Forfeit" : "AlreadyFinished";
                DepartLocked(room, c, "Withdrawal");
            }
            finally { Monitor.Exit(room.Sync); }
            ReleaseIfNotified(room);
            return Ok(request.RequestId, new LeaveBattleReceiptDto(room.Id, outcome));
        }));
    public Task<BattleReply<ChatReceiptDto>> SendChatAsync(BattleConnectionHandle handle, SendChatRequest request, CancellationToken ct = default)
        => Ordinary(handle, request.RequestId, "SendChat", request, (c, _) =>
        {
            Room? room; lock (gate) room = rooms.GetValueOrDefault(request.RoomId);
            if (room is null || !room.Players.Contains(c)) return Fail<ChatReceiptDto>(request.RequestId, "MATCH_NOT_FOUND");
            lock (room.Sync)
            {
                if (c.Closing != 0 || c.Ticket.ExpiresAt <= clock.GetUtcNow()) return Fail<ChatReceiptDto>(request.RequestId, "SESSION_EXPIRED");
                if (room.Phase is not (Phase.Preparing or Phase.Countdown or Phase.RoundOpen or Phase.Intermission))
                    return Fail<ChatReceiptDto>(request.RequestId, "CHAT_UNAVAILABLE");
                if (!Permit(c.ChatWindow, options.ChatMessagesPerWindow, options.ChatWindowSeconds))
                    return Fail<ChatReceiptDto>(request.RequestId, "CHAT_RATE_LIMITED", options.ChatWindowSeconds * 1000);
                var message = new ChatMessageDto(room.Id, Guid.NewGuid(), "p" + (Array.IndexOf(room.Players, c) + 1),
                    c.Name, request.Text, Utc());
                foreach (var player in room.Players) Emit(player, "ChatMessageReceived", message);
                return Ok(request.RequestId, new ChatReceiptDto(room.Id, message.MessageId, message.SentAtUtc));
            }
        }, true, ct);
    // A failed asynchronous transport send requests Abort; it is not proof of transport termination.
    public void RequestTransportAbort(BattleConnectionHandle handle)
    { var c = Get(handle, true); if (c is not null) RequestClose(c, "Disconnection", force: true); }
    public void RequestAccountInvalidation(BattleConnectionHandle handle)
    { var c = Get(handle, true); if (c is not null) RequestClose(c, "AccountUnavailable", force: true); }
    public Task<BattleReply<AnswerReceiptDto>> SubmitAnswerAsync(BattleConnectionHandle handle, SubmitAnswerRequest request, CancellationToken ct = default)
        => Ordinary(handle, request.RequestId, "SubmitAnswer", request, (c, _) =>
        {
            Room? room; lock (gate) room = rooms.GetValueOrDefault(request.RoomId);
            if (room is null || !room.Players.Contains(c)) return Fail<AnswerReceiptDto>(request.RequestId, "MATCH_NOT_FOUND");
            lock (room.Sync)
            {
                if (c.Closing != 0 || c.Ticket.ExpiresAt <= clock.GetUtcNow()) return Fail<AnswerReceiptDto>(request.RequestId, "SESSION_EXPIRED");
                var index = Array.IndexOf(room.Players, c);
                var known = room.AcceptedAnswers.GetValueOrDefault((request.RoundId, index));
                if (known is not null) return known.ChoiceId == request.ChoiceId
                    ? Ok(request.RequestId, known with { IsDuplicate = true }) : Fail<AnswerReceiptDto>(request.RequestId, "ANSWER_ALREADY_SUBMITTED");
                var round = room.Current;
                if (round is null) return Fail<AnswerReceiptDto>(request.RequestId, "ROUND_NOT_OPEN");
                if (round.Id != request.RoundId) return Fail<AnswerReceiptDto>(request.RequestId, "STALE_ROUND");
                if (room.Phase != Phase.RoundOpen) return Fail<AnswerReceiptDto>(request.RequestId, "ROUND_NOT_OPEN");
                if (clock.GetTimestamp() >= round.Deadline)
                { CloseRoundLocked(room); return Fail<AnswerReceiptDto>(request.RequestId, "ANSWER_TOO_LATE"); }
                if (!room.Questions[room.Number - 1].Choices.Any(choice => choice.ChoiceId == request.ChoiceId))
                    return Fail<AnswerReceiptDto>(request.RequestId, "INVALID_CHOICE");
                var receipt = new AnswerReceiptDto(room.Id, round.Id, request.ChoiceId, Utc(), false);
                round.Answers[index] = receipt; room.AcceptedAnswers.Add((round.Id, index), receipt);
                Emit(room.Players[1 - index], "OpponentAnswered", new OpponentAnsweredDto(room.Id, round.Id, "p" + (index + 1), true));
                if (round.Answers.All(a => a is not null)) CloseRoundLocked(room);
                return Ok(request.RequestId, receipt);
            }
        }, true, ct);
}

