using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CodyPlus.BLL.Services.CodingBattle;
using CodyPlus.DAL.DTOs.CodingBattle;
using CodyPlus.PL.Hubs;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;

internal static class CodingBattleHubChecks
{
    private static int assertions;
    public static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException("FAIL Battle Hub: " + label);
        assertions++; Console.WriteLine("PASS Battle Hub: " + label);
    }
    private static Guid Id() => Guid.NewGuid();
    private static bool Success(JsonElement reply) => reply.GetProperty("success").GetBoolean();
    private static string? Error(JsonElement reply) => reply.GetProperty("error").ValueKind == JsonValueKind.Null ? null : reply.GetProperty("error").GetProperty("code").GetString();
    private static Task<JsonElement> Init(BattleWireClient client, Guid? id = null) => client.Invoke("InitializeLobby", new { requestId = id ?? Id() });
    private static Task<JsonElement> Find(BattleWireClient client) => client.Invoke("FindOpponent", new { requestId = Id() });
    private static Task<JsonElement> Answer(BattleWireClient client, JsonElement round, string choice = "c3", Guid? id = null)
        => client.Invoke("SubmitAnswer", new { requestId = id ?? Id(), roomId = round.GetProperty("roomId"), roundId = round.GetProperty("roundId"), choiceId = choice });
    private static Task<JsonElement> Chat(BattleWireClient client, JsonElement roomId, string? text, Guid? id = null)
        => client.Invoke("SendChat", new { requestId = id ?? Id(), roomId, text, senderName = "Untrusted spoof", score = 999 });
    private static Task WaitTimer(BattleHubFixture f, string utc)
    {
        var due = f.Clock.GetTimestamp() + (DateTimeOffset.Parse(utc) - f.Clock.GetUtcNow()).Ticks;
        return BattleFixture.Until(() => f.Clock.HasTimerDue(due));
    }
    private static async Task<JsonElement> Open(BattleHubFixture f, BattleWireClient a, int n = 1)
    {
        var start = n == 1 ? (await a.Event("CountdownStarted")).GetProperty("battleStartsAtUtc").GetString()!
            : (await a.Event("RoundClosed", q => q.GetProperty("roundNumber").GetInt32() == n - 1)).GetProperty("nextRoundStartsAtUtc").GetString()!;
        await WaitTimer(f, start);
        f.Clock.Advance(DateTimeOffset.Parse(start) - f.Clock.GetUtcNow());
        var round = await a.Event("RoundStarted", q => q.GetProperty("roundNumber").GetInt32() == n);
        await WaitTimer(f, round.GetProperty("deadlineUtc").GetString()!);
        return round;
    }
    private static async Task<JsonElement> Pair(BattleWireClient a, BattleWireClient b, int occurrence = 1)
    {
        Check(Success(await Find(a)) && Success(await Find(b)), "two real clients admitted to matchmaking");
        var first = await a.Event("MatchFound", occurrence: occurrence);
        var second = await b.Event("MatchFound", occurrence: occurrence);
        Check(first.GetProperty("roomId").GetString() == second.GetProperty("roomId").GetString(), "two real clients receive identical private room");
        return first;
    }
    public static async Task RunAsync()
    {
        assertions = 0;
        await DisabledAndMissingPreparer();
        await AuthenticationAndOrigins();
        await GameplayAndChat();
        await EligibilityAndAccountChanges();
        await BudgetAndPhysicalTermination();
        await DeparturesAndIsolation();
        await ExitResourceExhaustion();
        await DispatcherBounds();
        await DispatcherGeneration();
        await FallbackTransports();
        await ConcurrentControlsAndScoring();
        await PreparationExitAndOverflow();
        Console.WriteLine($"Battle Hub loopback checks passed: {assertions} assertions. Real isolated JWT/Kestrel/LongPolling, isolated SQLite, fake questions; no external providers.");
    }
    private static async Task DisabledAndMissingPreparer()
    {
        await using (var f = await BattleHubFixture.Create(new()))
        {
            using var response = await f.Negotiate(f.Token("a"));
            Check(response.StatusCode == HttpStatusCode.NotFound && f.Preparation.Calls == 0, "disabled feature exposes no Hub or fake gameplay path");
        }
        var failed = false;
        try { await using var f = await BattleHubFixture.Create(withPreparer: false); }
        catch (InvalidOperationException ex) { failed = ex.Message.Contains("production question preparer", StringComparison.Ordinal); }
        Check(failed, "enabled startup without a production preparer fails safely");
    }
    private static async Task AuthenticationAndOrigins()
    {
        await using var f = await BattleHubFixture.Create();
        foreach (var (token, expected, label) in new[]
        {
            ((string?)null, HttpStatusCode.Unauthorized, "anonymous"),
            ("not-a-token", HttpStatusCode.Unauthorized, "invalid"),
            (f.Token("a", wrongKey:true), HttpStatusCode.Unauthorized, "bad signature"),
            (f.Token("a", lifetime:-90), HttpStatusCode.Unauthorized, "expired"),
            (f.Token("admin"), HttpStatusCode.Forbidden, "Admin-only"),
            (f.Token("inactive"), HttpStatusCode.Unauthorized, "deactivated"),
            (f.Token("a", stamp:"not-the-stored-stamp"), HttpStatusCode.Unauthorized, "changed stamp")
        })
        {
            using var response = await f.Negotiate(token);
            Check(response.StatusCode == expected, label + " negotiate rejected by actual JWT/role validation");
        }
        using (var preflight = new HttpRequestMessage(HttpMethod.Options, CodingBattleHub.Route + "/negotiate"))
        {
            preflight.Headers.Add("Origin", "http://localhost:5173");
            preflight.Headers.Add("Access-Control-Request-Method", "POST");
            preflight.Headers.Add("Access-Control-Request-Headers", "authorization,x-csrf-token");
            using var response = await f.Http.SendAsync(preflight);
            Check(response.Headers.GetValues("Access-Control-Allow-Origin").Single() == "http://localhost:5173"
                && response.Headers.GetValues("Access-Control-Allow-Credentials").Single() == "true", "existing localhost credentialed CORS preflight preserved");
        }
        using (var bad = await f.Negotiate(f.Token("a"), "https://unapproved.example.invalid"))
            Check(bad.StatusCode == HttpStatusCode.Forbidden, "unapproved browser origin rejected before negotiate");
        var denied = false;
        try { await using var bad = await BattleWireClient.Connect(f, f.Token("a"), false, "https://unapproved.example.invalid", transport:"WebSockets"); }
        catch (InvalidOperationException) { denied = true; }
        Check(denied, "actual WebSocket handshake rejects an unauthorized Origin");
        foreach(var invalid in new[]{"", "not-a-token", f.Token("admin"), f.Token("a",lifetime:-90), f.Token("inactive")})
        {
            var rejected=false;
            try{await using var bad=await BattleWireClient.Connect(f,invalid,false,"http://localhost:5173",transport:"WebSockets");}
            catch(InvalidOperationException){rejected=true;}
            Check(rejected,"direct WebSocket rejects missing/invalid/unauthorized identity");
        }
        // A transport must retain the same token and account throughout negotiation/start.
        var rejectedSwitch = false;
        try { await using var changed = await BattleWireClient.Connect(f, f.Token("b"), true, "http://localhost:5173", negotiateToken:f.Token("c")); }
        catch (InvalidOperationException) { rejectedSwitch = true; }
        Check(rejectedSwitch, "negotiation cannot be transferred to a different token/account");
        using (var protectedApi = await f.Http.GetAsync("/api/battle-test/protected?access_token=forbidden"))
            Check(protectedApi.StatusCode == HttpStatusCode.Unauthorized, "query credentials are not accepted by REST endpoints");
        using (var notHub = await f.Http.GetAsync("/hubs/coding-battle-extra?access_token=forbidden"))
            Check(notHub.StatusCode == HttpStatusCode.NotFound, "lookalike Hub path is not mapped");
        using (var query = await f.Http.GetAsync("/hubs/coding-battle?access_token=forbidden"))
            Check(query.StatusCode == HttpStatusCode.BadRequest, "query authentication is forbidden, including with a valid header");
        var a = await f.Connect("d"); var init = await Init(a);
        Check(Success(init) && init.GetProperty("data").GetProperty("isEligible").GetBoolean(), "Battle-only header JWT authenticates an eligible student");
        var pending = await f.Connect("partial");
        var partial = await Init(pending);
        Check(Success(partial) && !partial.GetProperty("data").GetProperty("isEligible").GetBoolean()
            && Error(await Find(pending)) == "NOT_ELIGIBLE", "certificate-ineligible student initializes locked and cannot queue");
        var second = await f.Connect("d");
        Check(Error(await Init(second)) == "CONNECTION_IN_USE" && Success(await Init(a)), "second real connection cannot evict the first owner");
        var hubMethods = typeof(CodingBattleHub).GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.DeclaredOnly)
            .Where(m => m.GetBaseDefinition().DeclaringType == typeof(CodingBattleHub)).Select(m => m.Name).Order().ToArray();
        Check(hubMethods.SequenceEqual(new[] { "CancelSearch", "FindOpponent", "InitializeLobby", "LeaveBattle", "SendChat", "SubmitAnswer" }), "Hub exposes exactly the six approved invocation methods");
        var options = f.App.Services.GetRequiredService<IOptions<HubOptions<CodingBattleHub>>>().Value;
        Check(options.MaximumParallelInvocationsPerClient == 4 && options.MaximumReceiveMessageSize == 8192
            && options.EnableDetailedErrors == false, "actual Hub limits preserve independent controls and suppress detailed errors");
        Check(f.Logs.All(line => !line.Contains("access_token=", StringComparison.OrdinalIgnoreCase)
            && !line.Contains("Bearer ey", StringComparison.Ordinal)), "application logs do not contain query JWTs");
        await f.AssertLearningUnchanged();
    }
    private static async Task GameplayAndChat()
    {
        await using var f = await BattleHubFixture.Create();
        var a = await f.Connect("a"); var b = await f.Connect("b"); await Init(a); await Init(b);
        var match = await Pair(a, b); var room = match.GetProperty("roomId");
        await a.Event("CountdownStarted"); await b.Event("CountdownStarted");
        Check(Success(await Chat(a, room, "مرحبا Cody! <b>plain text</b>")), "Arabic/English HTML-like chat accepted during countdown");
        var messageA = await a.Event("ChatMessageReceived"); var messageB = await b.Event("ChatMessageReceived");
        Check(messageA.GetRawText() == messageB.GetRawText() && messageA.GetProperty("text").GetString() == "مرحبا Cody! <b>plain text</b>"
            && messageA.GetProperty("senderName").GetString() == "Example a", "chat reaches both clients unchanged with server-owned sender identity");
        Check(Error(await Chat(a, room, " ")) == "CHAT_EMPTY" && Error(await Chat(a, room, new string('x',201))) == "CHAT_TOO_LONG", "empty and oversized chat rejected");
        var emoji=string.Concat(Enumerable.Repeat("😀",100));
        Check(Success(await Chat(b,room,emoji))&&Error(await Chat(b,room,emoji+"😀"))=="CHAT_TOO_LONG", "chat limit counts UTF-16 code units");
        var chatId = Id(); var chat = await Chat(a, room, "same message", chatId);
        Check((await Chat(a, room, "same message", chatId)).GetRawText() == chat.GetRawText(), "same-ID chat replays exact receipt without another broadcast");
        Check(Error(await Chat(a, room, "different", chatId)) == "REQUEST_ID_CONFLICT", "chat request ID binds the exact payload");
        var outsider = await f.Connect("c"); await Init(outsider);
        Check(Error(await Chat(outsider, room, "not my room")) == "MATCH_NOT_FOUND", "nonparticipant cannot chat in another room");
        for (var i=0;i<3;i++) Check(Success(await Chat(a, room, "quota "+i)), "chat quota admits message " + (i+3));
        Check(Error(await Chat(a, room, "sixth")) == "CHAT_RATE_LIMITED", "sixth unique chat in ten seconds rejected");
        for(var n=1;n<=5;n++)
        {
            var round = await Open(f,a,n); var peer = await b.Event("RoundStarted",q=>q.GetProperty("roundNumber").GetInt32()==n);
            Check(round.GetProperty("question").GetRawText() == peer.GetProperty("question").GetRawText(), "identical serialized questions and choice ordering in round "+n);
            Check(!round.GetRawText().Contains("correctChoiceId",StringComparison.Ordinal) && !round.GetRawText().Contains("explanation",StringComparison.Ordinal),
                "actual RoundStarted payload has no answer key: "+n);
            if(n==2)
            {
                var deadline = round.GetProperty("deadlineUtc").GetString()!;
                f.Clock.Advance(DateTimeOffset.Parse(deadline)-f.Clock.GetUtcNow());
                var timed = await a.Event("RoundClosed",q=>q.GetProperty("roundNumber").GetInt32()==n);
                Check(timed.GetProperty("results").EnumerateArray().All(r=>r.GetProperty("status").GetString()=="TimeOut"&&r.GetProperty("pointsAwarded").GetInt32()==0),
                    "real clients receive authoritative timeout closure with no fabricated answers");
            }
            else
            {
                if(n==1) Check(Success(await Chat(b,room,"open round")),"chat available during an open round");
                var requestId=Id(); var accepted=await Answer(a,round,id:requestId);
                Check(Success(accepted) && (await Answer(a,round,id:requestId)).GetRawText()==accepted.GetRawText(), "answer receipt replay does not rescore: "+n);
                var opponent=await b.Event("OpponentAnswered",q=>q.GetProperty("roundId").GetString()==round.GetProperty("roundId").GetString());
                Check(opponent.EnumerateObject().Select(p=>p.Name).Order().SequenceEqual(new[]{"answered","opponentPlayerId","roomId","roundId"}), "OpponentAnswered leaks no choice or correctness: "+n);
                Check(Success(await Answer(b,round,"c1")), "second player closes the round: "+n);
                var closed=await a.Event("RoundClosed",q=>q.GetProperty("roundNumber").GetInt32()==n);
                Check(closed.GetProperty("correctChoiceId").GetString()=="c3"
                    && DateTimeOffset.Parse(closed.GetProperty("closedAtUtc").GetString()!) < DateTimeOffset.Parse(round.GetProperty("deadlineUtc").GetString()!),
                    "key appears only at early closure: "+n);
                if(n==1) Check(Success(await Chat(b,room,"intermission")),"chat available during intermission");
            }
        }
        Check(a.Data("MatchFinished").Length==0, "final result is not delivered before three-second display interval");
        Check(Error(await Chat(a,room,"after last round"))=="CHAT_UNAVAILABLE", "chat unavailable after final round closes");
        var last=await a.Event("RoundClosed",q=>q.GetProperty("roundNumber").GetInt32()==5);
        await WaitTimer(f,last.GetProperty("matchResultAtUtc").GetString()!);
        f.Clock.Advance(TimeSpan.FromSeconds(3));
        var finish=await a.Event("MatchFinished"); var other=await b.Event("MatchFinished");
        Check(finish.GetProperty("outcome").GetString()=="Victory" && other.GetProperty("outcome").GetString()=="Defeat"
            && finish.GetProperty("scoreboard")[0].GetProperty("score").GetInt32()==4
            && finish.GetProperty("scoreboard")[1].GetProperty("score").GetInt32()==0, "five rounds produce exactly four points and one personalized final outcome");
        await Pair(a,b,2); await a.Event("CountdownStarted",occurrence:2);
        var newRoom=a.Data("MatchFound").Last().GetProperty("roomId");
        Check(newRoom.GetString()!=room.GetString(), "Play Again creates a new room without reconnecting");
        Check(Success(await a.Invoke("LeaveBattle",new{requestId=Id(),roomId=newRoom})), "withdrawal during countdown cancels the next match");
        await b.Event("BattleCancelled",q=>q.GetProperty("roomId").GetString()==newRoom.GetString());
        Check(Error(await Chat(a,newRoom,"cancelled"))=="CHAT_UNAVAILABLE","chat unavailable in a cancelled room");
        foreach(var client in new[]{a,b})
        {
            var envelopes=client.Events.Select(e=>e.Envelope).ToArray();
            Check(envelopes.Select(e=>e.GetProperty("sequence").GetInt64()).SequenceEqual(Enumerable.Range(1,envelopes.Length).Select(i=>(long)i)),
                "actual transport event sequence is contiguous and ordered");
            Check(envelopes.All(e=>e.EnumerateObject().Select(p=>p.Name).Order().SequenceEqual(new[]{"connectionSessionId","data","sequence","serverTimeUtc"})),
                "actual serialized event envelope contains exactly approved fields");
        }
        await f.AssertLearningUnchanged();
    }
    private static async Task EligibilityAndAccountChanges()
    {
        await using(var f=await BattleHubFixture.Create())
        {
            var tokenA=f.Token("a");var tokenB=f.Token("b");
            var a=await f.Connect("a",tokenA);var b=await f.Connect("b",tokenB); var requestId=Id();await Init(a,requestId);await Init(b);
            await f.Change("a",u=>u.SecurityStamp=Guid.NewGuid().ToString());
            await AssertInvalidAccount(f,a,tokenA,requestId,"cached receipt replay still rechecks current database security stamp");
            await a.Closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Check(a.PhysicalClosed.Task.IsCompletedSuccessfully&&!a.LocallyStopped,"server Abort physically ends Long Polling without client-initiated stopping");
            await BattleFixture.Until(()=>f.Engine.Snapshot().Connections==1);
            Check(Success(await Init(b)), "account invalidation closes only its own connection");
            await f.Change("b",u=>u.IsDeactivated=true);
            await AssertInvalidAccount(f,b,tokenB,Id(),"established student is rejected after account deactivation");
        }
        await using(var f=await BattleHubFixture.Create())
        {
            var token=f.Token("a");var a=await f.Connect("a",token);await Init(a);await f.Change("a",removeRole:true);
            await AssertInvalidAccount(f,a,token,Id(),"removed User role rejected on established connection");
        }
        await using(var f=await BattleHubFixture.Create())
        {
            var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var batch=new TaskCompletionSource<IReadOnlyList<BattlePreparedQuestion>>(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Preparation.Handler=(_,_)=>{entered.TrySetResult();return batch.Task;};
            var a=await f.Connect("a");var b=await f.Connect("b");await Init(a);await Init(b);
            try
            {
                await Pair(a,b);await entered.Task;
                await f.Change("a",removeCompletion:true);
                batch.SetResult(BattleFakePreparation.Questions(5));
                var cancel=await a.Event("BattleCancelled");
                Check(cancel.GetProperty("reason").GetString()=="PreparationFailed"&&a.Data("CountdownStarted").Length==0,
                    "real persisted eligibility is rechecked before countdown");
            }
            finally{batch.TrySetResult(BattleFakePreparation.Questions(5));}
        }
    }
    private static async Task AssertInvalidAccount(BattleHubFixture f, BattleWireClient client, string token, Guid requestId, string label)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, CodingBattleHub.Route + "?id=" + Uri.EscapeDataString(client.ConnectionToken!));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer",token);
        request.Content = new StringContent(JsonSerializer.Serialize(new { type=1,invocationId="security-probe",target="InitializeLobby",arguments=new[]{new{requestId}} })+"\u001e");
        using var response = await f.Http.SendAsync(request);
        Check(response.StatusCode==HttpStatusCode.Unauthorized,label+" at the authenticated transport boundary");
        await client.Closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }
    private static async Task BudgetAndPhysicalTermination()
    {
        await using(var f=await BattleHubFixture.Create())
        {
            var a=await f.Connect("a",f.Token("a",300));await Init(a);var queue=await Find(a);
            Check(Success(queue), "sufficient validated token lifetime permits queue admission");
            var due=f.Clock.GetTimestamp()+TimeSpan.FromSeconds(20).Ticks;
            await BattleFixture.Until(()=>f.Clock.HasTimerDue(due));
            f.Clock.Advance(TimeSpan.FromSeconds(20));
            var ending=await a.Event("SessionEnding");
            Check(ending.GetProperty("reason").GetString()=="TokenExpiring"&&f.Engine.Snapshot().QueuedStudents==0, "real transport receives token-budget SessionEnding and queue removal");
            await WaitTimer(f,ending.GetProperty("closesAtUtc").GetString()!);
            f.Clock.Advance(TimeSpan.FromSeconds(5));
            await a.Closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await BattleFixture.Until(()=>f.Engine.Snapshot().Connections==0&&f.Dispatcher.ActiveConnections==0);
            Check(true, "captured Abort closes the real WebSocket and releases capacity after observed termination");
        }
        await using(var f=await BattleHubFixture.Create())
        {
            var a=await f.Connect("a",f.Token("a",2));await Init(a);await a.Event("SessionEnding");
            Check(Error(await Find(a))=="SESSION_EXPIRED", "closing short-token connection cannot enter matchmaking");
            await a.Closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Check(f.Clock.GetTimestamp()==0, "framework CloseOnAuthenticationExpiration closes transport without advancing the fake core clock");
            Check(a.PhysicalClosed.Task.IsCompletedSuccessfully&&!a.LocallyStopped,"framework expiry ends the actual WebSocket transport");
        }
    }
    private static async Task DeparturesAndIsolation()
    {
        await using var f=await BattleHubFixture.Create(new(){Enabled=true,RoundCount=1});
        var a=await f.Connect("a");var b=await f.Connect("b");var c=await f.Connect("c");var d=await f.Connect("d");
        foreach(var client in new[]{a,b,c,d})await Init(client);
        var ab=await Pair(a,b);var cd=await Pair(c,d);await c.Event("CountdownStarted");
        var round=await Open(f,a);await c.Event("RoundStarted");
        await Chat(a,ab.GetProperty("roomId"),"private to a/b");await b.Event("ChatMessageReceived");
        Check(c.Data("ChatMessageReceived").Length==0&&d.Data("ChatMessageReceived").Length==0
            &&c.Events.All(e=>!e.Envelope.GetProperty("data").TryGetProperty("roomId",out var room)||room.GetString()!=ab.GetProperty("roomId").GetString()),
            "independent rooms receive no foreign chat or gameplay events");
        await a.Disconnect();
        var won=await b.Event("MatchFinished");
        Check(won.GetProperty("reason").GetString()=="Disconnection"&&won.GetProperty("outcome").GetString()=="Victory", "real transport departure forfeits active match exactly once");
        Check(Success(await c.Invoke("LeaveBattle",new{requestId=Id(),roomId=cd.GetProperty("roomId")})), "active voluntary withdrawal succeeds");
        Check((await d.Event("MatchFinished")).GetProperty("reason").GetString()=="Withdrawal", "opponent receives authoritative withdrawal outcome");
        await f.App.StopAsync();
        await Task.WhenAll(b.Closed.Task,c.Closed.Task,d.Closed.Task).WaitAsync(TimeSpan.FromSeconds(10));
        Check(f.Engine.Snapshot() is {Connections:0,Rooms:0}&&f.Dispatcher.ActiveConnections==0, "host shutdown closes real connections and cleans coordinator/dispatcher");
        await f.AssertLearningUnchanged();
    }
    private static async Task ExitResourceExhaustion()
    {
        await using var f=await BattleHubFixture.Create();
        var a=await f.Connect("a");await Init(a);var queue=await Find(a);
        for(var i=0;i<126;i++)
        {
            if(i>0&&i%20==0)f.Clock.Advance(TimeSpan.FromSeconds(10));
            Check(Success(await Init(a)), "real ordinary receipt admitted "+i);
        }
        Check(Error(await Find(a))=="SERVER_BUSY", "all 128 real connection receipts filled");
        JsonElement last=default;
        for(var i=0;i<31;i++){last=await Find(a);if(Error(last)=="RATE_LIMITED")break;}
        Check(Error(last)=="RATE_LIMITED", "normal invocation quota exhausted on real connection");
        var requestId=Id();
        var cancel=await a.Invoke("CancelSearch",new{requestId,queueEntryId=queue.GetProperty("data").GetProperty("queueEntryId")});
        Check(Success(cancel)&&f.Engine.Snapshot().QueuedStudents==0, "real CancelSearch bypasses full normal receipt cache and quota");
        Check((await a.Invoke("CancelSearch",new{requestId,queueEntryId=queue.GetProperty("data").GetProperty("queueEntryId")})).GetRawText()==cancel.GetRawText(),
            "real control receipt replays without ordinary admission");
    }

    private static async Task FallbackTransports()
    {
        foreach(var transport in new[]{"LongPolling"})
        {
            await using var f=await BattleHubFixture.Create();
            var a=await f.Connect("a",transport:transport);var b=await f.Connect("b");
            Check(Success(await Init(a))&&Success(await Init(b)), transport+" authenticates real protocol clients");
            var pair=await Pair(a,b);await a.Event("CountdownStarted");await b.Event("CountdownStarted");
            var left=await a.Invoke("LeaveBattle",new{requestId=Id(),roomId=pair.GetProperty("roomId")});
            Check(Success(left)&&left.GetProperty("data").GetProperty("outcome").GetString()=="Cancelled", transport+" sends owned exit and receives completion");
            await b.Event("BattleCancelled");
            await a.Disconnect();
            await BattleFixture.Until(()=>f.Engine.Snapshot().Connections==1);
            Check(Success(await Init(b)), transport+" termination cleans only its own capacity");
            var c=await f.Connect("c",f.Token("c",300),transport:transport);await Init(c);await Find(c);
            var budget=f.Clock.GetTimestamp()+TimeSpan.FromSeconds(20).Ticks;
            await BattleFixture.Until(()=>f.Clock.HasTimerDue(budget));f.Clock.Advance(TimeSpan.FromSeconds(20));
            var ending=await c.Event("SessionEnding");await WaitTimer(f,ending.GetProperty("closesAtUtc").GetString()!);
            f.Clock.Advance(TimeSpan.FromSeconds(5));await c.Closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Check(c.PhysicalClosed.Task.IsCompletedSuccessfully&&!c.LocallyStopped,transport+" server Abort ends actual transport without client stop");
            await BattleFixture.Until(()=>f.Engine.Snapshot().Connections==1);
            Check(Success(await Init(b)),transport+" captured Abort terminates only the intended real connection");
        }
    }
    private static async Task ConcurrentControlsAndScoring()
    {
        await using(var f=await BattleHubFixture.Create(new(){Enabled=true,RoundCount=1}))
        {
            var a=await f.Connect("a");var b=await f.Connect("b");await Init(a);await Init(b);await Pair(a,b);
            var round=await Open(f,a);
            var go=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task<JsonElement> Submit(BattleWireClient client){await go.Task;return await Answer(client,round);}
            var first=Submit(a);var second=Submit(b);go.SetResult();await Task.WhenAll(first,second);
            var closed=await a.Event("RoundClosed");
            Check(Success(first.Result)&&Success(second.Result)&&closed.GetProperty("results").EnumerateArray().All(r=>r.GetProperty("pointsAwarded").GetInt32()==1),
                "overlapping real invocations score exactly once per player");
            await WaitTimer(f,closed.GetProperty("matchResultAtUtc").GetString()!);f.Clock.Advance(TimeSpan.FromSeconds(3));
            Check((await a.Event("MatchFinished")).GetProperty("outcome").GetString()=="Draw"
                &&(await b.Event("MatchFinished")).GetProperty("outcome").GetString()=="Draw"
                &&a.Data("RoundClosed").Length==1&&a.Data("MatchFinished").Length==1, "concurrent real answers produce one immutable Draw");
        }
        await using(var f=await BattleHubFixture.Create(new(){Enabled=true,RoundCount=1}))
        {
            var a=await f.Connect("a");var b=await f.Connect("b");await Init(a);await Init(b);await Pair(a,b);var round=await Open(f,a);
            var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            f.AccessBarrier.Before=async(identity,ct)=>{if(identity.UserId=="a"){entered.TrySetResult();await release.Task.WaitAsync(ct);}};
            var pending=Answer(a,round);
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                var leave=await a.Invoke("LeaveBattle",new{requestId=Id(),roomId=round.GetProperty("roomId")});
                Check(Success(leave)&&leave.GetProperty("data").GetProperty("outcome").GetString()=="Forfeit",
                    "real exit is processed while ordinary invocation awaits scoped account validation");
                var final=await b.Event("MatchFinished");
                Check(final.GetProperty("reason").GetString()=="Withdrawal"&&final.GetProperty("scoreboard")[0].GetProperty("score").GetInt32()==0,
                    "in-flight unvalidated answer cannot award points after exit");
            }
            finally{release.TrySetResult();f.AccessBarrier.Before=null;}
            Check(!Success(await pending), "late ordinary completion cannot reopen a terminal real match");
        }
        await using(var f=await BattleHubFixture.Create(new(){Enabled=true,RoundCount=1,InvocationsPerWindow=2,RequestCacheCapacity=2}))
        {
            var a=await f.Connect("a");var b=await f.Connect("b");await Init(a);await Init(b);var pair=await Pair(a,b);var round=await Open(f,a);
            Check(Error(await Answer(a,round))=="RATE_LIMITED", "active real connection ordinary quota exhausted");
            f.Clock.Advance(TimeSpan.FromSeconds(5));
            Check(Error(await Answer(a,round))=="SERVER_BUSY", "active real connection ordinary receipt cache exhausted");
            Check(Success(await a.Invoke("LeaveBattle",new{requestId=Id(),roomId=pair.GetProperty("roomId")})), "real LeaveBattle bypasses exhausted normal resources");
            Check((await b.Event("MatchFinished")).GetProperty("reason").GetString()=="Withdrawal", "exhausted caller still exits with correct forfeit");
        }
    }
    private static async Task PreparationExitAndOverflow()
    {
        await using(var f=await BattleHubFixture.Create())
        {
            var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var batch=new TaskCompletionSource<IReadOnlyList<BattlePreparedQuestion>>(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Preparation.Handler=(_,_)=>{entered.TrySetResult();return batch.Task;};
            var a=await f.Connect("a");var b=await f.Connect("b");await Init(a);await Init(b);
            try
            {
                var pair=await Pair(a,b);await entered.Task;
                Check(Success(await Chat(a,pair.GetProperty("roomId"),"preparing")), "real chat is available during preparation");
                await b.Event("ChatMessageReceived");
                Check(Success(await a.Invoke("LeaveBattle",new{requestId=Id(),roomId=pair.GetProperty("roomId")})), "real preparation cancellation succeeds");
                Check((await b.Event("BattleCancelled")).GetProperty("reason").GetString()=="PlayerLeft", "preparation exit cancels without a winner");
                batch.SetResult(BattleFakePreparation.Questions(5));
                await BattleFixture.Until(()=>((SemaphoreSlim)BattleProbe.Field(f.Engine,"preparationSlots")).CurrentCount==1);
                Check(a.Data("CountdownStarted").Length==0&&a.Data("MatchFinished").Length==0, "late fake preparation cannot resurrect a real cancelled match");
            }
            finally{batch.TrySetResult(BattleFakePreparation.Questions(5));}
        }
        await using(var f=await BattleHubFixture.Create(new(){Enabled=true,OutboundQueueCapacity=1}))
        {
            var a=await f.Connect("a");var b=await f.Connect("b");await Init(a);await Init(b);await Find(a);
            try{await Find(b);}catch(InvalidOperationException){/* Abort may preempt completion by contract */}
            await Task.WhenAll(a.Closed.Task,b.Closed.Task).WaitAsync(TimeSpan.FromSeconds(10));
            await BattleFixture.Until(()=>f.Engine.Snapshot().Connections==0&&f.Dispatcher.ActiveConnections==0);
            Check(true,"real outbound overflow invokes captured Abort and generation-scoped cleanup");
        }
    }
    private static async Task DispatcherGeneration()
    {
        var context=new BattleSlowHubContext();await using var dispatcher=new BattleEventDispatcher(context,new(){Enabled=true});
        var old=Id();var current=Id();var failures=0;
        Check(dispatcher.Register("fast",old,CancellationToken.None),"old dispatcher generation admitted");
        dispatcher.Remove("fast",old);
        await Task.WhenAll(((System.Collections.IDictionary)BattleProbe.Field(dispatcher,"workers")).Values.Cast<Task>()).WaitAsync(TimeSpan.FromSeconds(5));
        Check(dispatcher.ActiveConnections==0&&dispatcher.OutstandingWorkers==0,"old dispatcher generation fully cleaned before reuse");
        Check(dispatcher.Register("fast",current,CancellationToken.None),"new generation may reuse a cleaned transport identifier");
        dispatcher.SetFailureHandler("fast",old,()=>Interlocked.Increment(ref failures));
        dispatcher.Remove("fast",old);
        Check(!dispatcher.TryPublish("fast","QueueStateChanged",new(old,1,"2026-11-30T00:00:00Z",new{}))
            &&dispatcher.TryPublish("fast","QueueStateChanged",new(current,1,"2026-11-30T00:00:00Z",new{}))
            &&failures==0,"stale removal/failure/event cannot affect the newer dispatcher generation");
        await context.FastDelivered.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }
    private static async Task DispatcherBounds()
    {
        var context=new BattleSlowHubContext();
        await using var dispatcher=new BattleEventDispatcher(context,new(){Enabled=true,OutboundQueueCapacity=2});
        var failed=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var generation=Id();
        Check(dispatcher.Register("slow",generation,CancellationToken.None)&&dispatcher.Register("fast",generation,CancellationToken.None), "isolated dispatcher admits bounded connections");
        dispatcher.SetFailureHandler("slow",generation,()=>failed.TrySetResult());
        BattleEventEnvelope Event(int n)=>new(generation,n,"2026-11-30T00:00:00Z",new{});
        Check(dispatcher.TryPublish("slow","QueueStateChanged",Event(1)), "first slow-client event accepted");
        await context.SlowEntered.Task;
        Check(dispatcher.TryPublish("slow","QueueStateChanged",Event(2))&&dispatcher.TryPublish("slow","QueueStateChanged",Event(3))
            &&!dispatcher.TryPublish("slow","QueueStateChanged",Event(4)), "blocked sender has bounded queue and overflow is rejected without waiting");
        await failed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(dispatcher.TryPublish("fast","QueueStateChanged",Event(1)), "slow client does not block independent dispatcher");
        await context.FastDelivered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await dispatcher.StopAsync(TimeSpan.FromSeconds(5));
        Check(dispatcher.OutstandingWorkers==0&&dispatcher.ActiveConnections==0, "dispatcher observes cancelled sends and releases queue/worker state");
    }
}

internal sealed class BattleSlowHubContext : IHubContext<CodingBattleHub>
{
    public readonly TaskCompletionSource SlowEntered=new(TaskCreationOptions.RunContinuationsAsynchronously);
    public readonly TaskCompletionSource FastDelivered=new(TaskCreationOptions.RunContinuationsAsynchronously);
    public IHubClients Clients {get;}
    public IGroupManager Groups => throw new NotSupportedException();
    public BattleSlowHubContext(){Clients=new Targets(this);}
    private sealed class Targets(BattleSlowHubContext owner):IHubClients
    {
        public IClientProxy Client(string connectionId)=>new Sender(owner,connectionId);
        public IClientProxy All=>throw new NotSupportedException();
        public IClientProxy AllExcept(IReadOnlyList<string> ids)=>throw new NotSupportedException();
        public IClientProxy Clients(IReadOnlyList<string> ids)=>throw new NotSupportedException();
        public IClientProxy Group(string name)=>throw new NotSupportedException();
        public IClientProxy GroupExcept(string name,IReadOnlyList<string> ids)=>throw new NotSupportedException();
        public IClientProxy Groups(IReadOnlyList<string> names)=>throw new NotSupportedException();
        public IClientProxy User(string name)=>throw new NotSupportedException();
        public IClientProxy Users(IReadOnlyList<string> names)=>throw new NotSupportedException();
    }
    private sealed class Sender(BattleSlowHubContext owner,string id):IClientProxy
    {
        public async Task SendCoreAsync(string method,object?[] args,CancellationToken cancellationToken=default)
        {
            if(id=="slow"){owner.SlowEntered.TrySetResult();await Task.Delay(Timeout.InfiniteTimeSpan,cancellationToken);}
            else owner.FastDelivered.TrySetResult();
        }
    }
}
