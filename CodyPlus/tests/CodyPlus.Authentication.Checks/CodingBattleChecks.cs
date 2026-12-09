using System.Text.Json;
using CodyPlus.BLL.Services.CodingBattle;
using CodyPlus.DAL.DTOs.CodingBattle;

internal static class CodingBattleChecks
{
    private static int assertions;
    public static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException("FAIL Coding Battle: " + label);
        Interlocked.Increment(ref assertions);
        Console.WriteLine("PASS Coding Battle: " + label);
    }
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static Guid Id() => Guid.NewGuid();
    public static async Task RunAsync()
    {
        assertions = 0;
        var defaults = new BattleOptions(); defaults.Validate();
        Check(!defaults.Enabled && defaults.RoundCount == 5 && defaults.RoundDurationSeconds == 40 && defaults.RequiredTokenSeconds == 280, "disabled defaults and five-round forty-second budget");
        foreach (var invalid in new[] { defaults with { RoundCount = 0 }, defaults with { RoundCount = 6 }, defaults with { RoundDurationSeconds = 41 },
            defaults with { MaxQueuedStudents = 1 }, defaults with { RequestCacheCapacity = 0 }, defaults with { ControlReceiptSlotsPerConnection = 1 }, defaults with { FinalResultDelaySeconds = 0 } })
        {
            var rejected = false; try { invalid.Validate(); } catch (ArgumentException) { rejected = true; }
            Check(rejected, "invalid options rejected");
        }
        await DisabledAndOwnership();
        await QueueAndCapacity();
        await FullMatch(5, 40, false);
        await AdmissionCutoff();
        await WorstCaseFortySecondMatch();
        await FullMatch(3, 15, true);
        await TimeoutsAndBoundaries();
        await ExitsAndFinality();
        await PreparationCancellation();
        await ExitResourceExhaustion();
        await RepeatedCyclesAndGeneration();
        await RaceChecks();
        await AdditionalBoundaries();
        await CancellationAndSchema();
        await ReceiptBindingRace();
        await AbandonedAccessIsBounded();
        await BudgetPairRace();
        await FullDefaultReceiptCacheExit();
        await ShutdownChecks();
        await CorrectiveLifecycleChecks();
        Console.WriteLine($"Coding Battle core offline checks passed: {assertions} assertions. Manual time, fake access/questions/sink; no transport, providers or database.");
    }
    private static async Task DisabledAndOwnership()
    {
        await using (var f = new BattleFixture(new()))
        {
            var h = f.Connect("off", "off");
            Check((await f.Engine.InitializeLobbyAsync(h, new(Id()))).Error?.Code == "BATTLE_UNAVAILABLE" && f.Preparation.Calls == 0, "disabled core performs no preparation");
        }
        await using (var f = new BattleFixture())
        {
            var a = await f.Student("a", false);
            Check((await f.Engine.FindOpponentAsync(a, new(Id()))).Error?.Code == "NOT_ELIGIBLE", "ineligible direct Find rejected");
            var second = f.Connect("tab", "a");
            Check((await f.Engine.InitializeLobbyAsync(second, new(Id()))).Error?.Code == "CONNECTION_IN_USE", "second tab cannot replace owner");
            Check((await f.Engine.InitializeLobbyAsync(a, new(Id()))).Success, "first connection remains usable");
            var noRole = f.Connect("admin", "admin"); f.Access.Users["admin"] = new(true, false, true, "Admin fixture");
            Check((await f.Engine.InitializeLobbyAsync(noRole, new(Id()))).Error?.Code == "ACCOUNT_UNAVAILABLE", "simulated Admin-only access rejected");
            var noInit = f.Connect("pending", "pending");
            Check((await f.Engine.FindOpponentAsync(noInit, new(Id()))).Error?.Code == "LOBBY_NOT_INITIALIZED", "uninitialized connection cannot queue");
            f.Clock.Advance(TimeSpan.FromSeconds(10));
            await BattleFixture.Until(() => f.Aborts >= 3);
            Check((await f.Engine.InitializeLobbyAsync(second, new(Id()))).Error?.Code == "SESSION_EXPIRED", "initialization watchdog aborts rejected tab");
        }
    }
    private static async Task QueueAndCapacity()
    {
        await using var f = new BattleFixture(new() { Enabled = true, MaxConcurrentRooms = 1, MaxQueuedStudents = 2 });
        var a = await f.Student("a"); var b = await f.Student("b"); var c = await f.Student("c"); var d = await f.Student("d"); var e = await f.Student("e");
        var id = Id(); var first = await f.Engine.FindOpponentAsync(a, new(id));
        var retry = await f.Engine.FindOpponentAsync(a, new(id));
        Check(first == retry && f.Engine.Snapshot().QueuedStudents == 1, "same Find ID replays exact receipt without duplicate queue");
        Check((await f.Engine.FindOpponentAsync(a, new(Id()))).Data?.QueueEntryId == first.Data?.QueueEntryId, "new Find ID returns existing queue entry");
        var cancelled = await f.Engine.CancelSearchAsync(a, new(Id(), first.Data!.QueueEntryId));
        Check(cancelled.Success && f.Engine.Snapshot().QueuedStudents == 0, "cancel before pairing removes queue atomically");
        var again = await f.Engine.FindOpponentAsync(a, new(Id()));
        Check((await f.Engine.CancelSearchAsync(a, new(Id(), first.Data.QueueEntryId))).Success && f.Engine.Snapshot().QueuedStudents == 1
            && (await f.Engine.FindOpponentAsync(a, new(Id()))).Data?.QueueEntryId == again.Data!.QueueEntryId, "known cancelled target replays with new ID without cancelling newer queue");
        Check((await f.Engine.FindOpponentAsync(b, new(Id()))).Success, "second distinct player pairs");
        await BattleFixture.Until(() => f.Sink.Data<CountdownDto>("a", "CountdownStarted").Length == 1);
        Check((await f.Engine.CancelSearchAsync(a, new(Id(), again.Data!.QueueEntryId))).Error?.Code == "SEARCH_ALREADY_MATCHED", "cancel after pairing does not silently withdraw");
        var fa = f.Sink.Data<MatchFoundDto>("a", "MatchFound").Single(); var fb = f.Sink.Data<MatchFoundDto>("b", "MatchFound").Single();
        Check(fa.RoomId == fb.RoomId && fa.YouPlayerId != fb.YouPlayerId && fa.Players.Count == 2, "distinct students receive one common private room");
        await f.Engine.FindOpponentAsync(c, new(Id())); await f.Engine.FindOpponentAsync(d, new(Id()));
        Check((await f.Engine.FindOpponentAsync(e, new(Id()))).Error?.Code == "QUEUE_FULL" && f.Engine.Snapshot().QueuedStudents == 2, "room and queue capacity remain bounded");
        Check((await f.Engine.FindOpponentAsync(a, new(Id()))).Error?.Code == "ALREADY_IN_MATCH", "one simultaneous room per student");
        Check((await f.Engine.LeaveBattleAsync(c, new(Id(), fa.RoomId))).Error?.Code == "MATCH_NOT_FOUND", "nonparticipant cannot withdraw another room");
    }
    private static async Task FullMatch(int count, int seconds, bool draw)
    {
        await using var f = new BattleFixture(new() { Enabled = true, RoundCount = count, RoundDurationSeconds = seconds });
        var a = await f.Student("a"); var b = await f.Student("b"); await f.Pair(a,b);
        for (var n = 1; n <= count; n++)
        {
            var round = await f.Open(a, n);
            Check(round.TotalRounds == count && round.RoundDurationSeconds == seconds, "settings propagate to round " + n);
            var peer = f.Sink.Data<RoundStartedDto>("b", "RoundStarted").Last();
            Check(JsonSerializer.Serialize(round.Question, Json) == JsonSerializer.Serialize(peer.Question, Json), "both players receive identical source and ordered choices " + n);
            Check(!JsonSerializer.Serialize(round, Json).Contains("correctChoiceId", StringComparison.Ordinal)
                && !JsonSerializer.Serialize(round, Json).Contains("explanation", StringComparison.Ordinal), "no answer key or explanation before closure " + n);
            var request = new SubmitAnswerRequest(Id(), round.RoomId, round.RoundId, "c3");
            var one = await f.Engine.SubmitAnswerAsync(a, request);
            Check(one.Success && f.Sink.Data<RoundClosedDto>("a", "RoundClosed").Length == n - 1, "first answer acknowledges without revealing correctness " + n);
            Check((await f.Engine.SubmitAnswerAsync(a, request)) == one, "same answer request replays exact receipt " + n);
            Check((await f.Engine.SubmitAnswerAsync(a, request with { RequestId = Id() })).Data?.IsDuplicate == true, "same accepted choice with new ID is idempotent " + n);
            Check((await f.Engine.SubmitAnswerAsync(a, request with { RequestId = Id(), ChoiceId = "c2" })).Error?.Code == "ANSWER_ALREADY_SUBMITTED", "accepted answer cannot be changed " + n);
            Check((await f.Engine.SubmitAnswerAsync(a, request with { ChoiceId = "c1" })).Error?.Code == "REQUEST_ID_CONFLICT", "same request ID different payload rejected " + n);
            Check((await f.Engine.SubmitAnswerAsync(b, new(Id(), round.RoomId, round.RoundId, draw ? "c3" : "c1"))).Success, "second answer accepted " + n);
            await BattleFixture.Until(() => f.Sink.Data<RoundClosedDto>("a", "RoundClosed").Length == n);
            var closed = f.Sink.Data<RoundClosedDto>("a", "RoundClosed").Last();
            Check(closed.Results[0].Status == "Correct" && closed.Results[0].TotalScore == n && closed.Results[1].Status == (draw ? "Correct" : "Incorrect"), "scores increment once and no speed points " + n);
            Check(DateTimeOffset.Parse(closed.ClosedAtUtc) < DateTimeOffset.Parse(round.DeadlineUtc), "both accepted closes early " + n);
            if (n < count) Check(closed.NextRoundStartsAtUtc is not null && closed.MatchResultAtUtc is null, "nonfinal result schedules intermission");
            else Check(closed.NextRoundStartsAtUtc is null && closed.MatchResultAtUtc is not null, "final result schedules final display only");
        }
        Check(f.Sink.Data<MatchFinishedDto>("a", "MatchFinished").Length == 0, "final result display is preserved for three seconds");
        f.Clock.Advance(TimeSpan.FromSeconds(2));
        Check(f.Sink.Data<MatchFinishedDto>("a", "MatchFinished").Length == 0, "final event not early at two seconds");
        f.Clock.Advance(TimeSpan.FromSeconds(1));
        await BattleFixture.Until(() => f.Sink.Data<MatchFinishedDto>("a", "MatchFinished").Length == 1);
        var finalA=f.Sink.Data<MatchFinishedDto>("a","MatchFinished").Single(); var finalB=f.Sink.Data<MatchFinishedDto>("b","MatchFinished").Single();
        Check(finalA.Outcome == (draw ? "Draw" : "Victory") && finalB.Outcome == (draw ? "Draw" : "Defeat") && finalA.Reason == "Completed", "server personalizes final winner/draw");
        Check(finalA.Scoreboard[0].Score == count && finalA.Scoreboard[1].Score == (draw ? count : 0), "final scores exactly match accepted round points");
        f.Clock.Advance(TimeSpan.FromSeconds(15)); await BattleFixture.Until(() => f.Engine.Snapshot().Rooms == 0);
        Check(f.Engine.Snapshot().QueuedStudents == 0, "finished room cleaned after bounded retention");
        foreach(var group in f.Sink.Events.GroupBy(e=>e.Connection))
            Check(group.Select(e=>e.Event.Sequence).SequenceEqual(Enumerable.Range(1,group.Count()).Select(i=>(long)i)), "event sequences remain contiguous for " + group.Key);
    }
    private static async Task AdmissionCutoff()
    {
        foreach(var lifetime in new[]{279,280})
        {
            await using var f=new BattleFixture();
            var a=await f.Student("a",lifetime:TimeSpan.FromSeconds(lifetime));
            await BattleFixture.Until(()=>f.Sink.Data<SessionEndingDto>("a","SessionEnding").Length==1);
            Check(!(await f.Engine.FindOpponentAsync(a,new(Id()))).Success&&f.Engine.Snapshot().QueuedStudents==0,
                "idle budget cutoff prevents a new match at or below 280 seconds: "+lifetime);
        }
    }
    private static async Task WorstCaseFortySecondMatch()
    {
        await using var f=new BattleFixture();
        Check(f.Options.RequiredTokenSeconds==280&&f.Options.RequiredTokenSeconds+f.Options.InitializationTimeoutSeconds==290,
            "forty-second default admission and issuance budgets are 280 and 290 seconds");
        Check(f.Options.RequiredTokenSeconds-f.Options.TokenSafetyMarginSeconds==250,
            "maximum preparation plus full five-round presentation is 250 seconds");
        var prepared=new TaskCompletionSource<IReadOnlyList<BattlePreparedQuestion>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var permissions=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var checking=0;
        f.Preparation.Handler=(_,_)=>prepared.Task;
        f.Access.Handler=async (identity,_)=>
        {
            if(prepared.Task.IsCompleted)
            {
                Interlocked.Increment(ref checking);
                BattleTestSignals.Pulse();
                await permissions.Task;
            }
            return f.Access.Users[identity.UserId];
        };
        var a=await f.Student("a",lifetime:TimeSpan.FromSeconds(281));
        var b=await f.Student("b",lifetime:TimeSpan.FromSeconds(281));
        Check((await f.Engine.FindOpponentAsync(a,new(Id()))).Success,"one second above the 280-second idle cutoff accepts first student");
        Check((await f.Engine.FindOpponentAsync(b,new(Id()))).Success,"one second above the 280-second idle cutoff pairs second student");
        await BattleFixture.Until(()=>f.Preparation.Calls==1);
        f.Clock.Advance(TimeSpan.FromSeconds(27));
        prepared.SetResult(BattleFakePreparation.Questions(5));
        await BattleFixture.Until(()=>Volatile.Read(ref checking)==1);
        f.Clock.Advance(TimeSpan.FromMilliseconds(2999));
        permissions.SetResult();
        await BattleFixture.Until(()=>f.Sink.Data<CountdownDto>("a","CountdownStarted").Length==1);
        for(var n=1;n<=5;n++)
        {
            var round=await f.Open(a,n);
            Check(DateTimeOffset.Parse(round.DeadlineUtc)-f.Clock.GetUtcNow()==TimeSpan.FromSeconds(40),"full forty-second deadline, round "+n);
            f.Clock.Advance(TimeSpan.FromSeconds(40));
            await BattleFixture.Until(()=>f.Sink.Data<RoundClosedDto>("a","RoundClosed").Length==n);
            Check(f.Sink.Data<RoundClosedDto>("a","RoundClosed").Last().Results.All(r=>r.Status=="TimeOut"),"unanswered round waits for its deadline "+n);
        }
        Check(f.Aborts==0&&f.Sink.Data<SessionEndingDto>("a","SessionEnding").Length==0,
            "near-worst-case preparation and all five full rounds finish before token/session termination");
        f.Clock.Advance(TimeSpan.FromSeconds(3));
        await BattleFixture.Until(()=>f.Sink.Data<MatchFinishedDto>("a","MatchFinished").Length==1);
        Check((await f.Engine.FindOpponentAsync(a,new(Id()))).Error?.Code is "TOKEN_EXPIRING" or "SESSION_EXPIRED",
            "Play Again requires a fresh token when the remaining lifetime cannot cover another match");
    }
    private static async Task TimeoutsAndBoundaries()
    {
        await using var f = new BattleFixture(new() { Enabled = true, RoundCount = 3 });
        var a=await f.Student("a");var b=await f.Student("b");await f.Pair(a,b);var round=await f.Open(a);
        await f.Engine.SubmitAnswerAsync(a,new(Id(),round.RoomId,round.RoundId,"c3"));
        f.Clock.Advance(TimeSpan.FromSeconds(39));
        Check(f.Sink.Data<RoundClosedDto>("a","RoundClosed").Length==0,"one unanswered player cannot close before deadline");
        f.Clock.Advance(TimeSpan.FromSeconds(1));
        var late=await f.Engine.SubmitAnswerAsync(b,new(Id(),round.RoomId,round.RoundId,"c3"));
        Check(!late.Success && late.Error?.Code is "ANSWER_TOO_LATE" or "ROUND_NOT_OPEN", "exact deadline refuses new answer independent of timer scheduling");
        await BattleFixture.Until(()=>f.Sink.Data<RoundClosedDto>("a","RoundClosed").Length==1);
        var close=f.Sink.Data<RoundClosedDto>("a","RoundClosed").Last();
        Check(close.ClosedAtUtc==round.DeadlineUtc && close.Results[1] is {Status:"TimeOut",ChoiceId:null,PointsAwarded:0},"TimeOut closes at authoritative deadline with no fabricated answer");
        var two=await f.Open(a,2);f.Clock.Advance(TimeSpan.FromSeconds(40));
        await BattleFixture.Until(()=>f.Sink.Data<RoundClosedDto>("a","RoundClosed").Length==2);
        Check(f.Sink.Data<RoundClosedDto>("a","RoundClosed").Last().Results.All(r=>r.Status=="TimeOut"&&r.PointsAwarded==0),"both unanswered score zero");
        var third=await f.Open(a,3);
        Check((await f.Engine.SubmitAnswerAsync(a,new(Id(),third.RoomId,two.RoundId,"c3"))).Error?.Code=="STALE_ROUND","old round cannot submit to current round");
        Check((await f.Engine.SubmitAnswerAsync(a,new(Id(),third.RoomId,third.RoundId,"no-choice"))).Error?.Code=="INVALID_CHOICE","invalid option rejected without consuming answer");
        f.Clock.Advance(TimeSpan.FromSeconds(40));await BattleFixture.Until(()=>f.Sink.Data<RoundClosedDto>("a","RoundClosed").Length==3);
    }
    private static async Task ExitsAndFinality()
    {
        await using (var f=new BattleFixture(new(){Enabled=true,RoundCount=1}))
        {
            var a=await f.Student("a");var b=await f.Student("b");var room=await f.Pair(a,b);
            var cancel=await f.Engine.LeaveBattleAsync(a,new(Id(),room));
            Check(cancel.Data?.Outcome=="Cancelled","withdraw before gameplay cancels without a winner");
            Check(f.Sink.Data<MatchFinishedDto>("b","MatchFinished").Length==0 && f.Sink.Data<BattleCancelledDto>("b","BattleCancelled").Length==1,"countdown cancellation sends no victory");
            f.Clock.Advance(TimeSpan.FromSeconds(40));
            Check(f.Sink.Data<RoundStartedDto>("a","RoundStarted").Length==0,"cancelled countdown cannot start a late round");
        }
        await using (var f=new BattleFixture(new(){Enabled=true,RoundCount=1}))
        {
            var a=await f.Student("a");var b=await f.Student("b");await f.Pair(a,b);var round=await f.Open(a);
            await f.Engine.SubmitAnswerAsync(a,new(Id(),round.RoomId,round.RoundId,"c3"));
            await f.Engine.SubmitAnswerAsync(b,new(Id(),round.RoomId,round.RoundId,"c1"));
            var after=await f.Engine.LeaveBattleAsync(a,new(Id(),round.RoomId));
            Check(after.Data?.Outcome=="AlreadyFinished","final round closure makes outcome immutable before display delay");
            await f.Engine.DisconnectAsync(a); f.Clock.Advance(TimeSpan.FromSeconds(3));
            await BattleFixture.Until(()=>f.Sink.Data<MatchFinishedDto>("b","MatchFinished").Length==1);
            Check(f.Sink.Data<MatchFinishedDto>("b","MatchFinished").Single().Outcome=="Defeat","disconnect cannot overturn completed final score");
        }
        foreach(var disconnect in new[]{false,true})
        {
            await using var f=new BattleFixture(new(){Enabled=true,RoundCount=1});
            var a=await f.Student("a");var b=await f.Student("b");await f.Pair(a,b);var round=await f.Open(a);
            if(disconnect)await f.Engine.DisconnectAsync(a);else Check((await f.Engine.LeaveBattleAsync(a,new(Id(),round.RoomId))).Data?.Outcome=="Forfeit","active voluntary leave forfeits");
            await BattleFixture.Until(()=>f.Sink.Data<MatchFinishedDto>("b","MatchFinished").Length==1);
            var won=f.Sink.Data<MatchFinishedDto>("b","MatchFinished").Single();
            Check(won.Outcome=="Victory"&&won.Reason==(disconnect?"Disconnection":"Withdrawal")&&won.Scoreboard.All(s=>s.Score==0),"forfeit winner is independent of score, disconnect="+disconnect);
        }
    }
    private static async Task PreparationCancellation()
    {
        await using var f=new BattleFixture();
        var pending=new TaskCompletionSource<IReadOnlyList<BattlePreparedQuestion>>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Preparation.Handler=(_,_)=>pending.Task;
        var a=await f.Student("a");var b=await f.Student("b");
        await f.Engine.FindOpponentAsync(a,new(Id()));await f.Engine.FindOpponentAsync(b,new(Id()));
        await BattleFixture.Until(()=>f.Preparation.Calls==1);
        var room=f.Sink.Data<MatchFoundDto>("a","MatchFound").Single().RoomId;
        Check((await f.Engine.LeaveBattleAsync(a,new(Id(),room))).Data?.Outcome=="Cancelled","withdraw while preparation awaits cancels room");
        pending.SetResult(BattleFakePreparation.Questions(5));
        await BattleFixture.Until(()=>f.Sink.Data<BattleCancelledDto>("b","BattleCancelled").Length==1);
        f.Clock.Advance(TimeSpan.FromSeconds(40));
        Check(f.Sink.Data<CountdownDto>("a","CountdownStarted").Length==0,"late uncooperative preparation cannot resurrect cancelled match");
    }
    private static async Task ExitResourceExhaustion()
    {
        foreach(var exhaustQuota in new[]{true,false})
        {
            var options=new BattleOptions(){Enabled=true,RoundCount=1,InvocationsPerWindow=exhaustQuota?2:30,RequestCacheCapacity=exhaustQuota?128:2};
            await using var f=new BattleFixture(options);var a=await f.Student("a");
            var found=await f.Engine.FindOpponentAsync(a,new(Id()));
            Check((await f.Engine.FindOpponentAsync(a,new(Id()))).Error?.Code==(exhaustQuota?"RATE_LIMITED":"SERVER_BUSY"),"ordinary resource exhaustion reproduced, quota="+exhaustQuota);
            var cancelRequest=new CancelSearchRequest(Id(),found.Data!.QueueEntryId);
            var cancelled=await f.Engine.CancelSearchAsync(a,cancelRequest);
            Check(cancelled.Success&&f.Engine.Snapshot().QueuedStudents==0,"CancelSearch bypasses ordinary exhausted resource");
            Check((await f.Engine.CancelSearchAsync(a,cancelRequest))==cancelled,"exit receipt replays in independent fixed slot");
            Check((await f.Engine.CancelSearchAsync(a,cancelRequest with { RequestId=Id() })).Success, "new-ID retry of known cancelled target succeeds despite ordinary exhaustion");
        }
        await using (var f=new BattleFixture(new(){Enabled=true,RoundCount=1,RequestCacheCapacity=2}))
        {
            var a=await f.Student("a");var b=await f.Student("b");await f.Pair(a,b);var round=await f.Open(a);
            Check((await f.Engine.SubmitAnswerAsync(a,new(Id(),round.RoomId,round.RoundId,"c3"))).Error?.Code=="SERVER_BUSY","active normal receipt cache exhausted");
            Check((await f.Engine.LeaveBattleAsync(a,new(Id(),round.RoomId))).Data?.Outcome=="Forfeit","LeaveBattle remains available with full normal cache");
        }
        await using (var f=new BattleFixture(new(){Enabled=true,ControlOperationsPerWindow=2}))
        {
            var a=await f.Student("a");var found=await f.Engine.FindOpponentAsync(a,new(Id()));
            await f.Engine.CancelSearchAsync(a,new(Id(),found.Data!.QueueEntryId));
            await f.Engine.CancelSearchAsync(a,new(Id(),Id()));await f.Engine.CancelSearchAsync(a,new(Id(),Id()));
            await BattleFixture.Until(()=>f.Aborts==1&&f.Engine.Snapshot().Connections==0);
            Check(f.Engine.Snapshot().QueuedStudents==0,"control abuse terminates own participation instead of trapping behind quota");
        }
    }
    private static async Task RepeatedCyclesAndGeneration()
    {
        await using var f=new BattleFixture(new(){Enabled=true,RoundCount=1});
        var a=await f.Student("a");var b=await f.Student("b");
        for(var cycle=0;cycle<3;cycle++)
        {
            var foundBefore=f.Sink.Data<CountdownDto>("a","CountdownStarted").Length;
            await f.Engine.FindOpponentAsync(a,new(Id()));await f.Engine.FindOpponentAsync(b,new(Id()));
            await BattleFixture.Until(()=>f.Sink.Data<CountdownDto>("a","CountdownStarted").Length==foundBefore+1);
            f.Clock.Advance(TimeSpan.FromSeconds(5));
            await BattleFixture.Until(()=>f.Sink.Data<RoundStartedDto>("a","RoundStarted").Length==cycle+1);
            var round=f.Sink.Data<RoundStartedDto>("a","RoundStarted").Last();
            await f.Engine.SubmitAnswerAsync(a,new(Id(),round.RoomId,round.RoundId,"c3"));await f.Engine.SubmitAnswerAsync(b,new(Id(),round.RoomId,round.RoundId,"c3"));
            f.Clock.Advance(TimeSpan.FromSeconds(3));await BattleFixture.Until(()=>f.Sink.Data<MatchFinishedDto>("a","MatchFinished").Length==cycle+1);
            if(cycle==0)
            {
                var next=await f.Engine.FindOpponentAsync(a,new(Id()));f.Clock.Advance(TimeSpan.FromSeconds(15));
                await BattleFixture.Until(()=>f.Engine.Snapshot().Rooms==0);
                Check(f.Engine.Snapshot().QueuedStudents==1,"old room cleanup does not release a newer queue reservation");
                await f.Engine.CancelSearchAsync(a,new(Id(),next.Data!.QueueEntryId));
            }
            else { f.Clock.Advance(TimeSpan.FromSeconds(15));await BattleFixture.Until(()=>f.Engine.Snapshot().Rooms==0); }
        }
        await f.Engine.DisconnectAsync(a);await BattleFixture.Until(()=>f.Engine.Snapshot().Connections==1);
        var replacement=await f.Student("a"); // same transport identifier, fresh generation and account
        await f.Engine.DisconnectAsync(a);
        Check((await f.Engine.InitializeLobbyAsync(replacement,new(Id()))).Success,"stale disconnect handle cannot abort replacement generation");
    }
    private static async Task RaceChecks()
    {
        for(var i=0;i<8;i++)
        {
            await using var f=new BattleFixture(new(){Enabled=true,RoundCount=1});
            var a=await f.Student("a");var b=await f.Student("b");await f.Pair(a,b);var round=await f.Open(a);
            var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var entered=0;
            async Task Barrier(){if(Interlocked.Increment(ref entered)==3)ready.TrySetResult();await ready.Task;}
            var one=Task.Run(async()=>{await Barrier();return await f.Engine.SubmitAnswerAsync(a,new(Id(),round.RoomId,round.RoundId,"c3"));});
            var two=Task.Run(async()=>{await Barrier();return await f.Engine.SubmitAnswerAsync(b,new(Id(),round.RoomId,round.RoundId,"c1"));});
            var time=Task.Run(async()=>{await Barrier();f.Clock.Advance(TimeSpan.FromSeconds(40));if(i%2==0)await f.Engine.LeaveBattleAsync(a,new(Id(),round.RoomId));});
            await Task.WhenAll(one,two,time);
            await BattleFixture.Until(()=>f.Sink.Data<RoundClosedDto>("b","RoundClosed").Length+f.Sink.Data<MatchFinishedDto>("b","MatchFinished").Length>0);
            f.Clock.Advance(TimeSpan.FromSeconds(3));
            await BattleFixture.Until(()=>f.Sink.Data<MatchFinishedDto>("b","MatchFinished").Length==1);
            Check(f.Sink.Data<RoundClosedDto>("b","RoundClosed").Length<=1&&f.Sink.Data<MatchFinishedDto>("b","MatchFinished").Length==1,"overlapping answer/deadline/withdrawal closes and finishes at most once: "+i);
            var final=f.Sink.Data<MatchFinishedDto>("b","MatchFinished").Single();
            var closed=f.Sink.Data<RoundClosedDto>("b","RoundClosed").SingleOrDefault();
            Check(final.Scoreboard[0].Score==(closed is not null && one.Result.Success ? 1 : 0) && final.Scoreboard[1].Score==0,
                "concurrent final score equals exactly the scored accepted answers: "+i);
            Check(final.Reason is "Completed" or "Withdrawal" && (final.Reason!="Withdrawal" || final.Outcome=="Victory")
                && f.Sink.Data<BattleCancelledDto>("b","BattleCancelled").Length==0, "race terminal is an exact allowed outcome: "+i);
            Check(closed is null || closed.Results[0].Status==(one.Result.Success?"Correct":"TimeOut")
                && closed.Results[1].Status==(two.Result.Success?"Incorrect":"TimeOut"), "race round results match immutable receipts: "+i);
        }
        await using (var f=new BattleFixture())
        {
            var a=await f.Student("a");var b=await f.Student("b");
            var q=await f.Engine.FindOpponentAsync(a,new(Id()));var barrier=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var pair=Task.Run(async()=>{await barrier.Task;return await f.Engine.FindOpponentAsync(b,new(Id()));});
            var cancel=Task.Run(async()=>{await barrier.Task;return await f.Engine.CancelSearchAsync(a,new(Id(),q.Data!.QueueEntryId));});
            barrier.SetResult();await Task.WhenAll(pair,cancel);
            Check(cancel.Result.Success||cancel.Result.Error?.Code=="SEARCH_ALREADY_MATCHED","cancel/pair race has exactly an approved outcome");
            Check(f.Engine.Snapshot().Rooms<=1,"concurrent pair/cancel creates no duplicate room");
        }
    }
    private static async Task ShutdownChecks()
    {
        var f=new BattleFixture(new(){Enabled=true,RoundCount=1});
        var a=await f.Student("a");var b=await f.Student("b");await f.Pair(a,b);await f.Open(a);
        await f.Engine.DisposeAsync();
        Check(f.Sink.Data<MatchFinishedDto>("a","MatchFinished").Length==0&&f.Sink.Data<BattleCancelledDto>("a","BattleCancelled").Single().Reason=="ServerShutdown","shutdown cancels active undecided room without fabricated forfeit");
        Check(f.Engine.RegisterConnection(new("late","late",f.Clock.GetUtcNow().AddHours(1),"fixture-stamp"),()=>{},CancellationToken.None) is null,"shutdown rejects new connections");
        await f.DisposeAsync();
    }
    private static async Task AdditionalBoundaries()
    {
        await using (var f=new BattleFixture(new(){Enabled=true,RoundCount=1,InvocationsPerWindow=2}))
        {
            var a=await f.Student("a");var b=await f.Student("b");await f.Pair(a,b);var r=await f.Open(a);
            Check((await f.Engine.SubmitAnswerAsync(a,new(Id(),r.RoomId,r.RoundId,"c3"))).Error?.Code=="RATE_LIMITED","active ordinary quota exhausted");
            Check((await f.Engine.LeaveBattleAsync(a,new(Id(),r.RoomId))).Success,"active Leave bypasses exhausted ordinary quota");
        }
        await using (var f=new BattleFixture(new(){Enabled=true,RoundCount=2}))
        {
            var a=await f.Student("a");var b=await f.Student("b");await f.Pair(a,b);var r=await f.Open(a);
            var blocked=new TaskCompletionSource<BattleAccess>(TaskCreationOptions.RunContinuationsAsynchronously);
            var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Access.Handler=(id,ct)=>{entered.TrySetResult();return blocked.Task;};
            var pending=f.Engine.SubmitAnswerAsync(a,new(Id(),r.RoomId,r.RoundId,"c3"));await entered.Task;
            Check((await f.Engine.LeaveBattleAsync(a,new(Id(),r.RoomId))).Data?.Outcome=="Forfeit","exit does not await an ordinary access-check in flight");
            blocked.SetResult(new(true,true,true,"Example a"));
            Check(!(await pending).Success,"late ordinary work cannot grade after withdrawal");
        }
        await using (var f=new BattleFixture())
        {
            var a=await f.Student("a");f.Sink.Refuse=true;await f.Engine.FindOpponentAsync(a,new(Id()));
            await BattleFixture.Until(()=>f.Aborts==1&&f.Engine.Snapshot().Connections==0);
            Check(f.Engine.Snapshot().QueuedStudents==0,"egress refusal invokes fake abort and removes matching eligibility");
        }
        await using (var f=new BattleFixture(new(){Enabled=true,MaxPendingConnections=1}))
        {
            f.Connect("pending","pending");
            Check(f.Engine.RegisterConnection(new("excess","excess",f.Clock.GetUtcNow().AddHours(1),"fixture-stamp"),()=>{},CancellationToken.None) is null,"pending connection capacity bounded");
        }
        await using (var f=new BattleFixture(new(){Enabled=true,MaxInitializedConnections=2}))
        {
            await f.Student("a");await f.Student("b");var c=f.Connect("c","c");f.Access.Users["c"]=new(true,true,true,"Example c");
            Check((await f.Engine.InitializeLobbyAsync(c,new(Id()))).Error?.Code=="ARENA_FULL","initialized connection capacity bounded");
        }
        await using (var f=new BattleFixture())
        {
            var a=await f.Student("a",lifetime:TimeSpan.FromSeconds(290));await f.Engine.FindOpponentAsync(a,new(Id()));
            f.Clock.Advance(TimeSpan.FromSeconds(10));await BattleFixture.Until(()=>f.Sink.Data<SessionEndingDto>("a","SessionEnding").Length==1);
            Check(f.Engine.Snapshot().QueuedStudents==0,"token budget removes waiting student before matching");
            f.Clock.Advance(TimeSpan.FromSeconds(5));await BattleFixture.Until(()=>f.Aborts==1);
            Check(f.Sink.Data<QueueStateDto>("a","QueueStateChanged").Last().Reason=="TokenExpiring","token-budget exit uses approved reason");
        }
        await using (var f=new BattleFixture())
        {
            var a=await f.Student("a");var b=await f.Student("b");await f.Pair(a,b);
            await f.Engine.DisconnectAsync(a);await BattleFixture.Until(()=>f.Sink.Data<BattleCancelledDto>("b","BattleCancelled").Length==1);
            Check(f.Sink.Data<MatchFinishedDto>("b","MatchFinished").Length==0,"disconnect during countdown cancels without win");
        }
        await using (var f=new BattleFixture(new(){Enabled=true,RoundCount=2}))
        {
            var a=await f.Student("a");var b=await f.Student("b");await f.Pair(a,b);var r=await f.Open(a);
            await f.Engine.SubmitAnswerAsync(a,new(Id(),r.RoomId,r.RoundId,"c3"));await f.Engine.SubmitAnswerAsync(b,new(Id(),r.RoomId,r.RoundId,"c1"));
            await f.Engine.LeaveBattleAsync(a,new(Id(),r.RoomId));
            var won=f.Sink.Data<MatchFinishedDto>("b","MatchFinished").Single();
            Check(won.Outcome=="Victory"&&won.Scoreboard[0].Score==1&&won.Scoreboard[1].Score==0,"intermission withdrawal awards opponent win even behind on score");
        }
        await using (var f=new BattleFixture())
        {
            f.Preparation.Handler=async(_,token)=>{await Task.Delay(Timeout.InfiniteTimeSpan,token);return [];};
            var a=await f.Student("a");var b=await f.Student("b");await f.Engine.FindOpponentAsync(a,new(Id()));await f.Engine.FindOpponentAsync(b,new(Id()));
            await BattleFixture.Until(()=>f.Preparation.Calls==1);f.Clock.Advance(TimeSpan.FromSeconds(30));
            await BattleFixture.Until(()=>f.Sink.Data<BattleCancelledDto>("a","BattleCancelled").Length==1);
            Check(f.Sink.Data<BattleCancelledDto>("a","BattleCancelled").Single().Reason=="PreparationFailed"&&f.Sink.Data<CountdownDto>("a","CountdownStarted").Length==0,"preparation budget failure cannot start partial batch");
        }
        await using (var f=new BattleFixture())
        {
            var people=new List<BattleConnectionHandle>();for(var i=0;i<6;i++)people.Add(await f.Student("p"+i));
            var start=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls=people.Select(p=>Task.Run(async()=>{await start.Task;return await f.Engine.FindOpponentAsync(p,new(Id()));})).ToArray();
            start.SetResult();await Task.WhenAll(calls);
            await BattleFixture.Until(()=>f.Sink.Events.Count(e=>e.Name=="MatchFound")==6);
            Check(f.Engine.Snapshot().Rooms==3&&f.Engine.Snapshot().QueuedStudents==0,"overlapping matchmaking pairs six students into exactly three rooms");
            Check(f.Sink.Events.Where(e=>e.Name=="MatchFound").GroupBy(e=>e.Connection).All(g=>g.Count()==1),"concurrent matching never reserves one student twice");
        }
    }
    private static async Task CancellationAndSchema()
    {
        await using (var f=new BattleFixture())
        {
            var a=await f.Student("a");
            var waiting=new TaskCompletionSource<BattleAccess>(TaskCreationOptions.RunContinuationsAsynchronously);
            var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Access.Handler=(identity,_)=>{Check(identity.SecurityStamp=="fixture-stamp","validated stamp metadata reaches the access abstraction without a raw JWT");entered.TrySetResult();return waiting.Task;};
            using var cancellation=new CancellationTokenSource();
            var call=f.Engine.FindOpponentAsync(a,new(Id()),cancellation.Token);await entered.Task;cancellation.Cancel();
            var cancelled=false;try{await call;}catch(OperationCanceledException){cancelled=true;}
            Check(cancelled&&f.Engine.Snapshot().QueuedStudents==0,"genuine caller cancellation propagates and cannot queue");
            waiting.SetResult(new(true,true,true,"Example a"));
        }
        await using (var f=new BattleFixture(new(){Enabled=true,RoundCount=1,CountdownSeconds=2}))
        {
            var a=await f.Student("a");var b=await f.Student("b");await f.Pair(a,b);
            f.Clock.Advance(TimeSpan.FromSeconds(1));
            Check(f.Sink.Data<RoundStartedDto>("a","RoundStarted").Length==0,"configured countdown does not open early");
            f.Clock.Advance(TimeSpan.FromSeconds(1));await BattleFixture.Until(()=>f.Sink.Data<RoundStartedDto>("a","RoundStarted").Length==1);
            var r=f.Sink.Data<RoundStartedDto>("a","RoundStarted").Single();
            var reply=await f.Engine.SubmitAnswerAsync(a,new(Id(),r.RoomId,r.RoundId,"c3"));
            var json=JsonSerializer.SerializeToElement(reply,Json);
            Check(json.EnumerateObject().Select(x=>x.Name).Order().SequenceEqual(new[]{"data","error","requestId","serverTimeUtc","success"}),"reply has only approved envelope fields");
            var visible=JsonSerializer.SerializeToElement(r.Question,Json);
            Check(visible.EnumerateObject().Select(x=>x.Name).Order().SequenceEqual(new[]{"choices","concept","prompt","questionId","sourceCode"}),"question has exactly approved visible DTO fields");
            var envelope=f.Sink.Events.Last(e=>e.Name=="RoundStarted").Event;
            Check(JsonSerializer.SerializeToElement(envelope,Json).EnumerateObject().Select(x=>x.Name).Order().SequenceEqual(new[]{"connectionSessionId","data","sequence","serverTimeUtc"}),"event name is not leaked into wire envelope");
            Check(!JsonSerializer.Serialize(reply,Json).Contains("fixture-stamp",StringComparison.Ordinal),"private identity metadata never appears in reply");
        }
        await BothDisconnectOrderings();
    }
    private static async Task ReceiptBindingRace()
    {
        for(var i=0;i<4;i++)
        {
            await using var f=new BattleFixture();var a=await f.Student("a");
            var search=await f.Engine.FindOpponentAsync(a,new(Id()));var sameId=Id();
            var barrier=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var normal=Task.Run(async()=>{await barrier.Task;return await f.Engine.FindOpponentAsync(a,new(sameId));});
            var control=Task.Run(async()=>{await barrier.Task;return await f.Engine.CancelSearchAsync(a,new(sameId,search.Data!.QueueEntryId));});
            barrier.SetResult();await Task.WhenAll(normal,control);
            Check(normal.Result.Success!=control.Result.Success,"concurrent ordinary/control ID binds to one operation only: "+i);
            Check(normal.Result.Error?.Code=="REQUEST_ID_CONFLICT"||control.Result.Error?.Code=="REQUEST_ID_CONFLICT","losing cross-method request gets binding conflict: "+i);
        }
    }
    private static async Task AbandonedAccessIsBounded()
    {
        await using var f=new BattleFixture(new(){Enabled=true,MaxInitializedConnections=2,MaxPendingConnections=1});
        var gates=new List<TaskCompletionSource<BattleAccess>>();
        f.Access.Handler=(_,_)=>{var gate=new TaskCompletionSource<BattleAccess>(TaskCreationOptions.RunContinuationsAsynchronously);gates.Add(gate);return gate.Task;};
        for(var i=0;i<3;i++)
        {
            var handle=f.Connect("blocked"+i,"blocked"+i);using var cancel=new CancellationTokenSource();
            var call=f.Engine.InitializeLobbyAsync(handle,new(Id()),cancel.Token);await BattleFixture.Until(()=>gates.Count==i+1);cancel.Cancel();
            try{await call;}catch(OperationCanceledException){}
            await f.Engine.DisconnectAsync(handle);
        }
        var last=f.Connect("last","last");
        Check((await f.Engine.InitializeLobbyAsync(last,new(Id()))).Error?.Code=="SERVER_BUSY"&&gates.Count==3,"connection churn cannot spawn unlimited abandoned access checks");
        foreach(var gate in gates)gate.SetResult(new(true,true,true,"Example fixture"));
        Check(f.Engine.Snapshot().InitializedConnections==0,"late cancelled access results cannot initialize disconnected actors");
    }
    private static async Task BudgetPairRace()
    {
        for(var iteration=0;iteration<4;iteration++)
        {
            await using var f=new BattleFixture();
            var a=await f.Student("a",lifetime:TimeSpan.FromSeconds(290));var b=await f.Student("b");
            await f.Engine.FindOpponentAsync(a,new(Id()));
            var barrier=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var time=Task.Run(async()=>{await barrier.Task;f.Clock.Advance(TimeSpan.FromSeconds(10));});
            var pair=Task.Run(async()=>{await barrier.Task;await f.Engine.FindOpponentAsync(b,new(Id()));});
            barrier.SetResult();await Task.WhenAll(time,pair);
            await BattleFixture.Until(()=>f.Sink.Data<CountdownDto>("a","CountdownStarted").Length>0||f.Sink.Data<SessionEndingDto>("a","SessionEnding").Length>0);
            var actor = BattleProbe.Connection(f.Engine, "a");
            Check(f.Sink.Data<MatchFoundDto>("a", "MatchFound").Length == 0 || actor.GetType().GetField("Close")!.GetValue(actor) is null, "paired admission retains no competing close intent");
            Check(!(f.Sink.Data<MatchFoundDto>("a","MatchFound").Length>0&&f.Sink.Data<SessionEndingDto>("a","SessionEnding").Length>0),"budget expiry cannot close a connection after pairing won atomic admission: "+iteration);
        }
    }
    private static async Task FullDefaultReceiptCacheExit()
    {
        await using var f=new BattleFixture();var a=await f.Student("a");
        var search=await f.Engine.FindOpponentAsync(a,new(Id()));var filled=true;
        for(var i=0;i<126;i++)
        {
            if(i>0&&i%20==0)f.Clock.Advance(TimeSpan.FromSeconds(10));
            filled&=(await f.Engine.InitializeLobbyAsync(a,new(Id()))).Success;
        }
        Check(filled&&(await f.Engine.FindOpponentAsync(a,new(Id()))).Error?.Code=="SERVER_BUSY","all 128 default ordinary receipts filled without eviction");
        BattleReply<QueueAdmissionDto>? blocked=null;
        for(var i=0;i<31;i++){blocked=await f.Engine.FindOpponentAsync(a,new(Id()));if(blocked.Error?.Code=="RATE_LIMITED")break;}
        Check(blocked?.Error?.Code=="RATE_LIMITED","ordinary quota exhausted while all 128 cache entries remain occupied");
        Check((await f.Engine.CancelSearchAsync(a,new(Id(),search.Data!.QueueEntryId))).Success&&f.Engine.Snapshot().QueuedStudents==0,"exit succeeds with default cache and normal quota both exhausted");
    }

    private static async Task CorrectiveLifecycleChecks()
    {
        await BoundedAbortAndDelayedTermination();
        await CancellationOutsideStateLocks();
        await DeterministicCancellationRetention(false);
        await DeterministicCancellationRetention(true);
        await AtomicCloseIntent();
        await HardExpiryEscalatesGrace();
        await AbsoluteTimerArming();
        await InitializationDeadlines();
        await PreparationReserve();
        await ShutdownTotalBudget();
        await TerminalPrivateCleanup();
    }
    private static async Task BoundedAbortAndDelayedTermination()
    {
        foreach (var kind in new[] { "registry", "room", "dispatch" })
        {
            await using var f = new BattleFixture(new() { Enabled = true, RoundCount = 1, ControlGateTimeoutMilliseconds = 20 });
            var a = await f.Student("a"); var b = await f.Student("b"); var id = await f.Pair(a, b); await f.Open(a);
            var c = BattleProbe.Connection(f.Engine, "a"); var room = BattleProbe.Room(f.Engine, id);
            var stateGate = kind == "registry" ? BattleProbe.Field(f.Engine, "gate")
                : kind == "room" ? BattleProbe.Gate(room) : BattleProbe.Field(c, "Dispatch");
            f.AutoTerminate = false;
            Task? exit = null;
            await using (var held = new BattleHeldGate(stateGate))
            {
                await held.Entered;
                // The real exit timeout requests closure; dispatch contention uses the same forced-close path.
                exit = kind == "dispatch" ? null : Task.Run(() => f.Engine.LeaveBattleAsync(a, new(Id(), id)));
                if (exit is null) BattleProbe.Invoke(f.Engine, "RequestClose", c, "Disconnection", false, true);
                await f.AbortSignals["a"].Task.WaitAsync(TimeSpan.FromSeconds(3));
                Check((int)BattleProbe.Field(c, "AbortRequested") == 1, "forced Abort requested without waiting for held " + kind + " gate");
                Check(((System.Collections.IDictionary)BattleProbe.Field(f.Engine, "connections")).Count == 2,
                    "Abort request alone does not free capacity: " + kind);
                // A repeated force request cannot invoke Abort again.
                BattleProbe.Invoke(f.Engine, "RequestClose", c, "AccountUnavailable", true, true);
                Check(f.Aborts == 1, "Abort requested at most once for captured generation: " + kind);
                if (exit is not null)
                {
                    // Its final Pump may itself be waiting for the deliberately held state gate.
                    _ = exit.ContinueWith(t => { _ = t.Exception; }, TaskScheduler.Default);
                }
            }
            if (exit is not null) await exit.WaitAsync(TimeSpan.FromSeconds(5));
            await BattleFixture.Until(() => f.Sink.Data<MatchFinishedDto>("b", "MatchFinished").Length == 1);
            Check(f.Engine.Snapshot().Connections == 2, "delayed transport termination remains counted: " + kind);
            f.TransportEnded("a");
            await BattleFixture.Until(() => f.Engine.Snapshot().Connections == 1);
            Check(f.Sink.Data<MatchFinishedDto>("b", "MatchFinished").Single() is { Outcome: "Victory", Reason: "Disconnection" },
                "deferred cleanup preserves forfeit semantics: " + kind);
            f.AutoTerminate = true;
        }
    }
    public static async Task RunRetentionChecksAsync()
    {
        assertions=0;
        await DeterministicCancellationRetention(true);
        await DeterministicCancellationRetention(false);
        await CancellationOutsideStateLocks();
        Console.WriteLine($"Battle retention checks passed: {assertions} assertions; no database or providers.");
    }
    private sealed class CancellationContinuationContext(bool queued) : SynchronizationContext
    {
        public readonly TaskCompletionSource Posted=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Started=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Completed=new(TaskCreationOptions.RunContinuationsAsynchronously);
        private SendOrPostCallback? callback;
        private object? state;
        public override void Post(SendOrPostCallback d,object? value)
        {
            if(queued){callback=d;state=value;Posted.TrySetResult();}
            else{Posted.TrySetResult();Started.TrySetResult();try{d(value);}finally{Completed.TrySetResult();}}
        }
        public Task Drain() => Task.Factory.StartNew(()=>
        {
            Started.TrySetResult();try{callback!(state);}finally{Completed.TrySetResult();}
        },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
    }
    private static async Task DeterministicCancellationRetention(bool queued)
    {
        await using var f=new BattleFixture();
        var context=new CancellationContinuationContext(queued);
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocked=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending=new TaskCompletionSource<IReadOnlyList<BattlePreparedQuestion>>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release=new ManualResetEventSlim();
        object? room=null;Task? drain=null;CancellationTokenSource? providerSource=null;
        f.Preparation.Handler=(_,token)=>
        {
            providerSource=(CancellationTokenSource)typeof(CancellationToken).GetField("_source",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(token)!;
            token.Register(()=>{blocked.TrySetResult(!Monitor.IsEntered(BattleProbe.Gate(room!))&&!Monitor.IsEntered(BattleProbe.Field(f.Engine,"gate")));release.Wait();});
            SynchronizationContext.SetSynchronizationContext(context);
            entered.TrySetResult();return pending.Task;
        };
        var a=await f.Student("a");var b=await f.Student("b");
        await f.Engine.FindOpponentAsync(a,new(Id()));await f.Engine.FindOpponentAsync(b,new(Id()));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        room=BattleProbe.Room(f.Engine,f.Sink.Data<MatchFoundDto>("a","MatchFound").Single().RoomId);
        // Both the deliberate blocker and Task.WaitAsync must be registered before cancellation.
        // The provider-entered signal alone precedes registration of the coordinator await.
        using(var readiness=new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        {
            while(true)
            {
                var registrations=typeof(CancellationTokenSource).GetField("_registrations",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(providerSource);
                var node=registrations?.GetType().GetField("Callbacks",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.NonPublic)?.GetValue(registrations);
                var count=0;
                while(node is not null&&count<8){count++;node=node.GetType().GetField("Next",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.NonPublic)!.GetValue(node);}
                if(count>=2)break;
                await Task.Delay(1,readiness.Token);
            }
        }
        // A marker posted through this context is the cancellation continuation itself.
        try
        {
            var leave=await f.Engine.LeaveBattleAsync(a,new(Id(),(Guid)BattleProbe.Field(room,"Id"))).WaitAsync(TimeSpan.FromSeconds(5));
            Check(leave.Data?.Outcome=="Cancelled","deterministic exit receipt: queued="+queued);
            Check(await blocked.Task.WaitAsync(TimeSpan.FromSeconds(5)),"deterministic cancellation owns no state gates: queued="+queued);
            await context.Posted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if(queued)drain=context.Drain();
            await context.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var deadline=(long)BattleProbe.Field(room,"RetainUntil");
            try { await BattleFixture.Until(()=>f.Clock.HasTimerDue(deadline)); }
            catch
            {
                Console.WriteLine($"RETENTION DIAGNOSTIC queued={queued}; registrations={f.Clock.TimerRegistrations(deadline)}; continuationCompleted={context.Completed.Task.IsCompleted}; providerCompleted={pending.Task.IsCompleted}; cancellationCompleted={((TaskCompletionSource)BattleProbe.Field(room,"CancellationDone")).Task.IsCompleted}; linkedDisposed={typeof(CancellationTokenSource).GetField("_disposed",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(providerSource)}");
                throw;
            }
            Check(f.Clock.TimerRegistrations(deadline)>0,"retention scheduled with cancellation callback still blocked: queued="+queued);
            Check(!pending.Task.IsCompleted&&!((TaskCompletionSource)BattleProbe.Field(room,"CancellationDone")).Task.IsCompleted,
                "preparation and cancellation remain incomplete at retention scheduling: queued="+queued);
            Check(((SemaphoreSlim)BattleProbe.Field(f.Engine,"preparationSlots")).CurrentCount==0,
                "preparation slot retained while provider cleanup is pending: queued="+queued);
            Console.WriteLine($"RETENTION CAPTURE queued={queued}; registrations={f.Clock.TimerRegistrations(deadline)}; continuationCompleted={context.Completed.Task.IsCompleted}; providerCompleted={pending.Task.IsCompleted}; cancellationCompleted={((TaskCompletionSource)BattleProbe.Field(room,"CancellationDone")).Task.IsCompleted}; linkedDisposed={typeof(CancellationTokenSource).GetField("_disposed",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(providerSource)}");
            f.Clock.Advance(TimeSpan.FromSeconds(15));
            await BattleFixture.Until(()=>f.Engine.Snapshot().Rooms==0);
            Check(f.Engine.Snapshot().RunningTasks>0,"blocked cleanup remains tracked after room removal: queued="+queued);
        }
        finally
        {
            release.Set();pending.TrySetResult(BattleFakePreparation.Questions(5));
            if(drain is not null)await drain.WaitAsync(TimeSpan.FromSeconds(5));
        }
        await BattleFixture.Until(()=>context.Completed.Task.IsCompleted);
        await BattleFixture.Until(()=>(bool)typeof(CancellationTokenSource).GetField("_disposed",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(providerSource)!);
        await BattleFixture.Until(()=>((SemaphoreSlim)BattleProbe.Field(f.Engine,"preparationSlots")).CurrentCount==1);
        Check(((TaskCompletionSource)BattleProbe.Field(room!,"CancellationDone")).Task.IsCompletedSuccessfully,
            "cancellation and linked disposal complete before capacity is reusable: queued="+queued);
        Check(context.Completed.Task.IsCompletedSuccessfully,"preparation cancellation continuation eventually completes: queued="+queued);
        Check(f.Engine.Snapshot().BackgroundFailures==0,"cleanup exceptions remain observed: queued="+queued);
    }
    private static async Task CancellationOutsideStateLocks()
    {
        await using var f = new BattleFixture();
        var providerEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callbackEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var pending = new TaskCompletionSource<IReadOnlyList<BattlePreparedQuestion>>(TaskCreationOptions.RunContinuationsAsynchronously);
        object? room = null;
        f.Preparation.Handler = (_, token) =>
        {
            token.Register(() =>
            {
                callbackEntered.TrySetResult(!Monitor.IsEntered(BattleProbe.Gate(room!))
                    && !Monitor.IsEntered(BattleProbe.Field(f.Engine, "gate")));
                release.Wait();
            });
            providerEntered.TrySetResult();
            return pending.Task;
        };
        var a = await f.Student("a"); var b = await f.Student("b");
        await f.Engine.FindOpponentAsync(a, new(Id())); await f.Engine.FindOpponentAsync(b, new(Id()));
        await providerEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var id = f.Sink.Data<MatchFoundDto>("a", "MatchFound").Single().RoomId;
        room = BattleProbe.Room(f.Engine, id);
        try
        {
            var leave = await f.Engine.LeaveBattleAsync(a, new(Id(), id)).WaitAsync(TimeSpan.FromSeconds(5));
            Check(leave.Data?.Outcome == "Cancelled", "blocked cancellation callback cannot block exit receipt");
            Check(await callbackEntered.Task.WaitAsync(TimeSpan.FromSeconds(5)), "cancellation callbacks own no registry or room state lock");
            using (var held = new ManualResetEventSlim())
            {
                var probe = Task.Run(() => { lock (BattleProbe.Gate(room)) held.Set(); });
                Check(held.Wait(TimeSpan.FromSeconds(3)), "room gate stays available while cancellation callback is blocked");
                await probe;
            }
            var retentionDeadline = (long)BattleProbe.Field(room, "RetainUntil");
            await BattleFixture.Until(() => f.Clock.HasTimerDue(retentionDeadline));
            f.Clock.Advance(TimeSpan.FromSeconds(15));
            await BattleFixture.Until(() => f.Engine.Snapshot().Rooms == 0);
            Check(f.Engine.Snapshot().RunningTasks > 0,
                "blocked cancellation remains tracked without extending terminal room retention");
        }
        finally { release.Set(); pending.TrySetResult(BattleFakePreparation.Questions(5)); }
    }
    private static async Task AtomicCloseIntent()
    {
        await using var f = new BattleFixture();
        var a = await f.Student("a"); var c = BattleProbe.Connection(f.Engine, "a");
        // White-box split at the reviewed race window: intent selected, worker not started yet.
        BattleProbe.Invoke(f.Engine, "SelectClose", c, "AuthenticationExpired", true);
        BattleProbe.Invoke(f.Engine, "Pump");
        BattleProbe.Invoke(f.Engine, "RequestClose", c, "Disconnection", false, false);
        await BattleFixture.Until(() => f.Sink.Data<SessionEndingDto>("a", "SessionEnding").Length == 1);
        var ending = f.Sink.Data<SessionEndingDto>("a", "SessionEnding").Single();
        Check(ending.Reason == "TokenExpiring" && f.Aborts == 0, "Pump and competing close preserve selected token-budget reason and grace");
        f.Clock.Advance(TimeSpan.FromSeconds(4));
        Check(f.Aborts == 0, "graceful close cannot abort before its selected deadline");
        f.Clock.Advance(TimeSpan.FromSeconds(1));
        await f.AbortSignals["a"].Task.WaitAsync(TimeSpan.FromSeconds(5));
        await BattleFixture.Until(() => f.Engine.Snapshot().Connections == 0);
        Check(f.Aborts == 1, "graceful deadline requests exactly one Abort");

        // Explicit egress/control escalation may shorten grace without rewriting the selected reason.
        var b = await f.Student("b"); var other = BattleProbe.Connection(f.Engine, "b");
        BattleProbe.Invoke(f.Engine, "RequestClose", other, "AccountUnavailable", true, false);
        await BattleFixture.Until(() => f.Sink.Data<SessionEndingDto>("b", "SessionEnding").Length == 1);
        BattleProbe.Invoke(f.Engine, "RequestClose", other, "Disconnection", false, true);
        await f.AbortSignals["b"].Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check((string)BattleProbe.Field(BattleProbe.Field(other, "Close"), "Reason") == "AccountUnavailable",
            "forced escalation preserves immutable close reason");
    }
    private static async Task AbsoluteTimerArming()
    {
        await using var f = new BattleFixture();
        var deadline = f.Clock.GetTimestamp() + TimeSpan.FromSeconds(10).Ticks;
        f.Clock.BeforeNextTimer = () => f.Clock.Advance(TimeSpan.FromSeconds(6), fire: false);
        var delay = (Task)BattleProbe.Invoke(f.Engine, "DelayTo", deadline, CancellationToken.None)!;
        await BattleFixture.Until(() => f.Clock.HasTimerDue(deadline));
        Check(!delay.IsCompleted, "partially elapsed absolute delay is rearmed for remaining time");
        f.Clock.Advance(TimeSpan.FromSeconds(4));
        await delay.WaitAsync(TimeSpan.FromSeconds(5));
        Check(f.Clock.GetTimestamp() == deadline, "timer registration cannot extend the original monotonic deadline");
    }
    private static async Task HardExpiryEscalatesGrace()
    {
        await using var f = new BattleFixture();
        await f.Student("short", lifetime: TimeSpan.FromSeconds(2));
        var actor = BattleProbe.Connection(f.Engine, "short");
        await BattleFixture.Until(() => f.Sink.Data<SessionEndingDto>("short", "SessionEnding").Length == 1);
        var intendedDeadline = (long)BattleProbe.Field(BattleProbe.Field(actor, "Close"), "AbortAt");
        f.Clock.Advance(TimeSpan.FromSeconds(2));
        await f.AbortSignals["short"].Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(f.Aborts == 1 && f.Clock.GetTimestamp() < intendedDeadline,
            "actual JWT expiry explicitly escalates an existing grace interval");
    }
    private static async Task InitializationDeadlines()
    {
        foreach (var seconds in new[] { 10, 11 })
        {
            await using var f = new BattleFixture();
            var h = f.Connect("pending", "pending");
            f.Access.Users["pending"] = new(true, true, true, "Example pending");
            var reads = 0;
            f.Access.Handler = (_, _) => { Interlocked.Increment(ref reads); return Task.FromResult(new BattleAccess(true, true, true, "Example pending")); };
            await using (var held = new BattleHeldGate(BattleProbe.Field(f.Engine, "gate")))
            {
                await held.Entered;
                f.Clock.Advance(TimeSpan.FromSeconds(seconds), fire: false);
                var result = await f.Engine.InitializeLobbyAsync(h, new(Id())).WaitAsync(TimeSpan.FromSeconds(3));
                Check(result.Error?.Code == "SESSION_EXPIRED" && reads == 0,
                    "initialization admission rejects at/after absolute deadline with watchdog delayed: " + seconds);
            }
            f.Clock.RunDue();
        }
        await using (var f = new BattleFixture())
        {
            var h = f.Connect("pending", "pending");
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var permission = new TaskCompletionSource<BattleAccess>(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Access.Handler = (_, _) => { entered.TrySetResult(); return permission.Task; };
            var initialization = f.Engine.InitializeLobbyAsync(h, new(Id()));
            await entered.Task;
            f.Clock.Advance(TimeSpan.FromSeconds(10), fire: false);
            permission.SetResult(new(true, true, true, "Example pending"));
            Check((await initialization).Error?.Code == "SESSION_EXPIRED" && f.Engine.Snapshot().InitializedConnections == 0,
                "asynchronous initialization cannot commit after crossing deadline");
            f.Clock.RunDue();
        }
    }
    private static async Task PreparationReserve()
    {
        await using (var f = new BattleFixture())
        {
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var result = new TaskCompletionSource<IReadOnlyList<BattlePreparedQuestion>>(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Preparation.Handler = (_, ct) => { ct.Register(() => cancelled.TrySetResult()); entered.TrySetResult(); return result.Task; };
            var a = await f.Student("a"); var b = await f.Student("b");
            await f.Engine.FindOpponentAsync(a, new(Id())); await f.Engine.FindOpponentAsync(b, new(Id()));
            await entered.Task;
            f.Clock.Advance(TimeSpan.FromSeconds(27));
            Check(!cancelled.Task.IsCompleted, "provider budget remains available before reserve boundary");
            f.Clock.Advance(TimeSpan.FromSeconds(1));
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await BattleFixture.Until(() => f.Sink.Data<BattleCancelledDto>("a", "BattleCancelled").Length == 1);
            Check(f.Sink.Data<BattleCancelledDto>("a", "BattleCancelled").Single().Reason == "PreparationFailed",
                "provider must stop at 28 seconds, preserving two-second finalization reserve");
            result.SetResult(BattleFakePreparation.Questions(5));
            await BattleFixture.Until(() => ((SemaphoreSlim)BattleProbe.Field(f.Engine, "preparationSlots")).CurrentCount == 1);
            Check(f.Sink.Data<CountdownDto>("a", "CountdownStarted").Length == 0, "late result after reserve deadline cannot resurrect room");
        }
        foreach (var finalizeInTime in new[] { true, false })
        {
            await using var f = new BattleFixture();
            var providerEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var batch = new TaskCompletionSource<IReadOnlyList<BattlePreparedQuestion>>(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Preparation.Handler = (_, _) => { providerEntered.TrySetResult(); return batch.Task; };
            var a = await f.Student("a"); var b = await f.Student("b");
            await f.Engine.FindOpponentAsync(a, new(Id())); await f.Engine.FindOpponentAsync(b, new(Id())); await providerEntered.Task;
            var accessEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var accessResult = new TaskCompletionSource<BattleAccess>(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Access.Handler = (_, _) => { accessEntered.TrySetResult(); return accessResult.Task; };
            f.Clock.Advance(TimeSpan.FromSeconds(27)); batch.SetResult(BattleFakePreparation.Questions(5));
            await accessEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            f.Clock.Advance(TimeSpan.FromSeconds(finalizeInTime ? 2 : 3));
            if (finalizeInTime)
            {
                accessResult.SetResult(new(true, true, true, "Example student"));
                await BattleFixture.Until(() => f.Sink.Data<CountdownDto>("a", "CountdownStarted").Length == 1);
                Check(f.Sink.Data<BattleCancelledDto>("a", "BattleCancelled").Length == 0, "reserved final access can finish at 29 seconds");
            }
            else
            {
                await BattleFixture.Until(() => f.Sink.Data<BattleCancelledDto>("a", "BattleCancelled").Length == 1);
                accessResult.SetResult(new(true, true, true, "Example student"));
                await BattleFixture.Until(() => ((SemaphoreSlim)BattleProbe.Field(f.Engine, "accessSlots")).CurrentCount == 40);
                Check(f.Sink.Data<CountdownDto>("a", "CountdownStarted").Length == 0, "final access cannot extend original 30-second deadline");
            }
        }
    }
    private static async Task ShutdownTotalBudget()
    {
        await using var f = new BattleFixture();
        var parent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var child = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var childEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        BattleProbe.Invoke(f.Engine, "Track", (Func<Task>)(async () =>
        {
            await parent.Task;
            BattleProbe.Invoke(f.Engine, "Track", (Func<Task>)(async () => { childEntered.TrySetResult(); await child.Task; }));
        }));
        var deadline = f.Clock.GetTimestamp() + TimeSpan.FromSeconds(5).Ticks;
        var stop = f.Engine.DisposeAsync().AsTask();
        await BattleFixture.Until(() => f.Clock.HasTimerDue(deadline));
        f.Clock.Advance(TimeSpan.FromSeconds(4)); parent.SetResult();
        await childEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(f.Clock.HasTimerDue(deadline) && f.Clock.TimerRegistrations(deadline) == 1
            && !f.Clock.HasTimerDue(f.Clock.GetTimestamp() + TimeSpan.FromSeconds(5).Ticks),
            "successive shutdown batches share one original deadline instead of restarting a timeout");
        f.Clock.AdjustUtc(TimeSpan.FromDays(-1));
        f.Clock.Advance(TimeSpan.FromSeconds(1));
        await stop.WaitAsync(TimeSpan.FromSeconds(5));
        Check(f.Clock.GetTimestamp() == deadline && f.Engine.Snapshot().RunningTasks > 0,
            "shutdown ends at one monotonic deadline across batches and reports outstanding work honestly");
        child.SetResult();
        await BattleFixture.Until(() => f.Engine.Snapshot().RunningTasks == 0);
        Check(f.Clock.ActiveTimers == 0, "bounded shutdown disposes wait timers after late work is observed");
    }
    private static async Task TerminalPrivateCleanup()
    {
        await using var f = new BattleFixture(new() { Enabled = true, RoundCount = 1 });
        var a = await f.Student("a"); var b = await f.Student("b"); var id = await f.Pair(a, b); var round = await f.Open(a);
        var room = BattleProbe.Room(f.Engine, id);
        var answer = new SubmitAnswerRequest(Id(), id, round.RoundId, "c3");
        await f.Engine.SubmitAnswerAsync(a, answer);
        await f.Engine.SubmitAnswerAsync(b, new(Id(), id, round.RoundId, "c1"));
        Check(((Array)BattleProbe.Field(room, "Questions")).Length == 0
            && room.GetType().GetField("Current")!.GetValue(room) is null
            && ((System.Collections.IDictionary)BattleProbe.Field(room, "AcceptedAnswers")).Count == 2,
            "terminal transition immediately clears private batch/current round and retains only accepted receipts");
        Check((await f.Engine.SubmitAnswerAsync(a, answer with { RequestId = Id() })).Data?.IsDuplicate == true,
            "accepted receipt survives private cleanup before final display");
        Check((await f.Engine.SubmitAnswerAsync(a, answer with { RequestId = Id(), ChoiceId = "c2" })).Error?.Code == "ANSWER_ALREADY_SUBMITTED",
            "private cleanup does not permit changing an accepted answer");
        f.Clock.Advance(TimeSpan.FromSeconds(3));
        await BattleFixture.Until(() => f.Sink.Data<MatchFinishedDto>("a", "MatchFinished").Length == 1);
        f.Clock.Advance(TimeSpan.FromSeconds(14));
        Check((await f.Engine.SubmitAnswerAsync(a, answer with { RequestId = Id() })).Data?.IsDuplicate == true,
            "accepted answer receipt remains available during terminal retention");
        f.Clock.Advance(TimeSpan.FromSeconds(1));
        await BattleFixture.Until(() => f.Engine.Snapshot().Rooms == 0);
        Check((await f.Engine.SubmitAnswerAsync(a, answer with { RequestId = Id() })).Error?.Code == "MATCH_NOT_FOUND",
            "new request after retention cannot access removed room");
    }
    private static async Task BothDisconnectOrderings()
    {
        await using (var f = new BattleFixture())
        {
            var a = await f.Student("a"); var b = await f.Student("b"); var id = await f.Pair(a, b); await f.Open(a);
            var room = BattleProbe.Room(f.Engine, id);
            var ca = BattleProbe.Connection(f.Engine, "a"); var cb = BattleProbe.Connection(f.Engine, "b");
            await using (var held = new BattleHeldGate(BattleProbe.Gate(room)))
            {
                await held.Entered;
                await f.Engine.DisconnectAsync(a); await f.Engine.DisconnectAsync(b);
                Check((int)BattleProbe.Field(ca, "Closing") == 1
                    && (int)BattleProbe.Field(cb, "Closing") == 1,
                    "both departures marked before terminal gate is released");
            }
            await BattleFixture.Until(() => room.GetType().GetField("Terminal")!.GetValue(room) is not null);
            var terminal = BattleProbe.Field(room, "Terminal");
            Check((bool)BattleProbe.Field(terminal, "Cancelled") && (string)BattleProbe.Field(terminal, "Reason") == "BothDisconnected",
                "both disconnected before decision cancels without a competitive winner");
            Check(f.Sink.Events.All(e => e.Name != "MatchFinished"), "both-disconnected cancellation emits no competitive final result");
        }
        await using (var f = new BattleFixture())
        {
            var a = await f.Student("a"); var b = await f.Student("b"); var id = await f.Pair(a, b); await f.Open(a);
            var room = BattleProbe.Room(f.Engine, id);
            await f.Engine.DisconnectAsync(a);
            await BattleFixture.Until(() => f.Sink.Data<MatchFinishedDto>("b", "MatchFinished").Length == 1);
            var terminal = BattleProbe.Field(room, "Terminal");
            await f.Engine.DisconnectAsync(b);
            await BattleFixture.Until(() => f.Engine.Snapshot().Connections == 0);
            Check(ReferenceEquals(terminal, BattleProbe.Field(room, "Terminal"))
                && f.Sink.Data<MatchFinishedDto>("b", "MatchFinished").Single() is { Outcome: "Victory", Reason: "Disconnection" },
                "forfeit decided before second disconnect stays immutable");
        }
    }
}
