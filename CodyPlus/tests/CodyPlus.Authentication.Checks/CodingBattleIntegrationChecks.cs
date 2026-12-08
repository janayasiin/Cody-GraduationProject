using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodyPlus.BLL.Services.CodingBattle;
using CodyPlus.BLL.Services.CodingChallenges;
using CodyPlus.DAL.Data;
using CodyPlus.DAL.Models;
using CodyPlus.PL.Extensions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

internal static class CodingBattleIntegrationChecks
{
    private static int assertions;
    private static readonly HashSet<string> methods = [];
    private static readonly HashSet<string> events = [];
    private static readonly List<double> invocationMilliseconds = [];
    private static readonly Dictionary<string,string[]> eventFields = new()
    {
        ["QueueStateChanged"] = ["queueEntryId","state","reason"],
        ["MatchFound"] = ["queueEntryId","roomId","youPlayerId","players","settings","scoreboard"],
        ["BattlePreparing"] = ["roomId","preparationDeadlineUtc"],
        ["CountdownStarted"] = ["roomId","countdownSeconds","battleStartsAtUtc"],
        ["RoundStarted"] = ["roomId","roundId","roundNumber","totalRounds","roundDurationSeconds","openedAtUtc","deadlineUtc","question","scoreboard"],
        ["OpponentAnswered"] = ["roomId","roundId","opponentPlayerId","answered"],
        ["RoundClosed"] = ["roomId","roundId","roundNumber","totalRounds","closedAtUtc","correctChoiceId","explanation","results","nextRoundStartsAtUtc","matchResultAtUtc"],
        ["MatchFinished"] = ["roomId","outcome","reason","winnerPlayerId","scoreboard","finishedAtUtc"],
        ["BattleCancelled"] = ["roomId","reason"],
        ["ChatMessageReceived"] = ["roomId","messageId","senderPlayerId","senderName","text","sentAtUtc"],
        ["SessionEnding"] = ["reason","message","closesAtUtc"]
    };
    private static readonly Dictionary<string,string[]> replyFields = new()
    {
        ["InitializeLobby"] = ["connectionSessionId","isEligible","studentName","settings"],
        ["FindOpponent"] = ["queueEntryId"], ["CancelSearch"] = ["queueEntryId"],
        ["SubmitAnswer"] = ["roomId","roundId","choiceId","acceptedAtUtc","isDuplicate"],
        ["SendChat"] = ["roomId","messageId","sentAtUtc"], ["LeaveBattle"] = ["roomId","outcome"]
    };
    internal static void Check(bool value,string name)
    {
        if(!value)throw new InvalidOperationException("FAIL Battle Integration: "+name);
        assertions++;Console.WriteLine("PASS Battle Integration: "+name);
    }
    internal static bool Success(JsonElement reply)=>reply.GetProperty("success").GetBoolean();
    internal static string? Error(JsonElement reply)=>reply.GetProperty("error").ValueKind==JsonValueKind.Null?null:reply.GetProperty("error").GetProperty("code").GetString();
    private static bool Keys(JsonElement element,IEnumerable<string> names)=>element.ValueKind==JsonValueKind.Object
        && element.EnumerateObject().Select(p=>p.Name).Order(StringComparer.Ordinal).SequenceEqual(names.Order(StringComparer.Ordinal));
    internal static async Task<JsonElement> Call(BattleWireClient client,string method,object request)
    {
        var stopwatch=Stopwatch.StartNew();
        var reply=await client.Invoke(method,request);
        invocationMilliseconds.Add(stopwatch.Elapsed.TotalMilliseconds);
        Check(Keys(reply,["requestId","success","data","error","serverTimeUtc"]),"serialized "+method+" reply envelope");
        if(Success(reply))
        {
            methods.Add(method);Check(Keys(reply.GetProperty("data"),replyFields[method]),"serialized "+method+" success DTO");
        }
        else Check(Keys(reply.GetProperty("error"),["code","message","retryAfterMilliseconds"]),"serialized "+method+" safe error DTO");
        return reply;
    }
    internal static Task<JsonElement> Init(BattleWireClient client)=>Call(client,"InitializeLobby",new{requestId=Guid.NewGuid()});
    internal static Task<JsonElement> Find(BattleWireClient client)=>Call(client,"FindOpponent",new{requestId=Guid.NewGuid()});
    internal static async Task Advance(BattleHubFixture fixture,string utc)
    {
        var instant=DateTimeOffset.Parse(utc,System.Globalization.CultureInfo.InvariantCulture);
        var due=fixture.Clock.GetTimestamp()+(instant-fixture.Clock.GetUtcNow()).Ticks;
        await BattleFixture.Until(()=>fixture.Clock.HasTimerDue(due));
        fixture.Clock.Advance(instant-fixture.Clock.GetUtcNow());
    }
    private static void VerifyEvents(BattleHubFixture fixture)
    {
        foreach(var client in fixture.Clients)
        {
            var received=client.Events.ToArray();
            Check(received.Select(e=>e.Envelope.GetProperty("sequence").GetInt64()).SequenceEqual(Enumerable.Range(1,received.Length).Select(n=>(long)n)),
                "real connection event ordering is contiguous");
            Check(received.Select(e=>e.Envelope.GetProperty("connectionSessionId").GetGuid()).Distinct().Count()<=1,"real connection envelopes retain one generation");
            foreach(var (name,envelope) in received)
            {
                Check(eventFields.TryGetValue(name,out var fields)&&Keys(envelope,["connectionSessionId","sequence","serverTimeUtc","data"])
                    &&Keys(envelope.GetProperty("data"),fields),"serialized event contract: "+name);
                events.Add(name);
                if(name=="RoundStarted")
                    Check(Keys(envelope.GetProperty("data").GetProperty("question"),["questionId","concept","prompt","sourceCode","choices"]),
                        "public round question excludes answer, expected output and explanation");
            }
        }
    }
    internal sealed class Pipeline
    {
        public readonly ConcurrentDictionary<string,string> Outputs=new();
        public readonly BattleTestJudge Judge=new();
        public readonly BattleProviderHttp Http;
        public bool FailGemini;
        public Pipeline()
        {
            Judge.Run=(code,_)=>Task.FromResult(new Judge0ExecutionResult(Judge0ExecutionStatus.Accepted,Outputs[code]));
            Http=new(async(request,token)=>
            {
                if(FailGemini)return new(HttpStatusCode.ServiceUnavailable);
                using var body=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                using var input=JsonDocument.Parse(body.RootElement.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString()!);
                var candidates=input.RootElement.GetProperty("plans").EnumerateArray().Select(plan=>
                    BattleProviderData.Candidate(BattleProviderData.Catalog.Templates.Single(t=>t.Id==plan.GetProperty("TemplateId").GetString()))).ToArray();
                foreach(var item in candidates)
                {
                    BattleProviderData.Catalog.TryRender(item,BattleProviderData.Limits,out var rendered);
                    Outputs[rendered.SourceCode]=BattleProviderData.Oracle(item.TemplateId,item.Parameters);
                }
                return BattleProviderData.Envelope(BattleProviderData.Batch(candidates));
            });
        }
        public Task<BattleHubFixture> Create(BattleOptions? options=null)=>BattleHubFixture.Create(options,withPreparer:false,configure:(services,configuration)=>
        {
            configuration["CodingChallenges:Gemini:ApiKey"]="fixture-only-key";
            services.AddHttpClient(CodingBattleQuestionExtensions.GeminiClientName).ConfigurePrimaryHttpMessageHandler(()=>Http);
            services.AddSingleton<IJudge0Client>(Judge);
        });
        public string Correct(JsonElement round)
        {
            var question=round.GetProperty("question");var code=question.GetProperty("sourceCode").GetString()!;
            var output=Outputs.TryGetValue(code,out var expected)?expected:
                BattleProviderData.FallbackBank().Questions.Single(q=>q.Rendered.SourceCode==code).Rendered.ExpectedOutput;
            return question.GetProperty("choices").EnumerateArray().Single(c=>BattleQuestionJson.Normalize(c.GetProperty("text").GetString()!)==BattleQuestionJson.Normalize(output))
                .GetProperty("choiceId").GetString()!;
        }
    }
    internal static async Task<JsonElement> Match(BattleHubFixture fixture,Pipeline pipeline,BattleWireClient a,BattleWireClient b,
        int occurrence,string strategy,bool chat=false)
    {
        Check(Success(await Find(a))&&Success(await Find(b)),"full pipeline matchmaking admits distinct eligible users");
        var found=await a.Event("MatchFound",occurrence:occurrence);await b.Event("MatchFound",occurrence:occurrence);
        var room=found.GetProperty("roomId").GetGuid();
        var countdown=await a.Event("CountdownStarted",d=>d.GetProperty("roomId").GetGuid()==room);await b.Event("CountdownStarted",d=>d.GetProperty("roomId").GetGuid()==room);
        var generationCalls=pipeline.Http.Calls;var executionCalls=pipeline.Judge.Calls;
        if(chat)
        {
            for(var i=0;i<5;i++)Check(Success(await Call(a,"SendChat",new{requestId=Guid.NewGuid(),roomId=room,text="Example message "+i})),"five real chat messages admitted");
            Check(Error(await Call(a,"SendChat",new{requestId=Guid.NewGuid(),roomId=room,text="Excess"}))=="CHAT_RATE_LIMITED","sixth chat is rate limited");
            await b.Event("ChatMessageReceived",occurrence:5);
        }
        await Advance(fixture,countdown.GetProperty("battleStartsAtUtc").GetString()!);
        var scores=new int[2];
        for(var number=1;number<=fixture.Options.RoundCount;number++)
        {
            var round=await a.Event("RoundStarted",d=>d.GetProperty("roomId").GetGuid()==room&&d.GetProperty("roundNumber").GetInt32()==number);
            var peer=await b.Event("RoundStarted",d=>d.GetProperty("roomId").GetGuid()==room&&d.GetProperty("roundNumber").GetInt32()==number);
            Check(round.GetRawText()==peer.GetRawText(),"both clients receive one immutable question and choice order");
            Check(BattleDifficultyPolicy.Level(BattleProviderData.SourceTemplates[round.GetProperty("question").GetProperty("sourceCode").GetString()!])==(BattleDifficulty)number,
                "real transport preserves the difficulty slot for round "+number);
            Check(round.GetProperty("roundDurationSeconds").GetInt32()==fixture.Options.RoundDurationSeconds
                &&DateTimeOffset.Parse(round.GetProperty("deadlineUtc").GetString()!)-DateTimeOffset.Parse(round.GetProperty("openedAtUtc").GetString()!)
                    ==TimeSpan.FromSeconds(fixture.Options.RoundDurationSeconds),"configured authoritative round duration");
            var correct=pipeline.Correct(round);
            var wrong=round.GetProperty("question").GetProperty("choices").EnumerateArray().First(c=>c.GetProperty("choiceId").GetString()!=correct).GetProperty("choiceId").GetString()!;
            var bothTimeout=number==2;
            if(!bothTimeout)
            {
                var firstChoice=strategy=="b"?wrong:correct;var secondChoice=strategy=="a"?wrong:correct;
                var request=new{requestId=Guid.NewGuid(),roomId=room,roundId=round.GetProperty("roundId").GetGuid(),choiceId=firstChoice};
                var receipt=await Call(a,"SubmitAnswer",request);
                Check(Success(receipt)&&(await Call(a,"SubmitAnswer",request)).GetRawText()==receipt.GetRawText(),"answer request replay returns exact receipt without extra score");
                var opponent=await b.Event("OpponentAnswered",d=>d.GetProperty("roundId").GetGuid()==request.roundId);
                Check(!opponent.TryGetProperty("choiceId",out _)&&!opponent.TryGetProperty("correct",out _),"opponent notification contains no answer or correctness");
                Check(Success(await Call(b,"SubmitAnswer",request with{requestId=Guid.NewGuid(),choiceId=secondChoice})),"second owned answer closes the round");
                if(firstChoice==correct)scores[0]++;if(secondChoice==correct)scores[1]++;
            }
            else
            {
                await Advance(fixture,round.GetProperty("deadlineUtc").GetString()!);
            }
            var closed=await a.Event("RoundClosed",d=>d.GetProperty("roomId").GetGuid()==room&&d.GetProperty("roundNumber").GetInt32()==number);
            await b.Event("RoundClosed",d=>d.GetProperty("roomId").GetGuid()==room&&d.GetProperty("roundNumber").GetInt32()==number);
            Check(closed.GetProperty("correctChoiceId").GetString()==correct
                &&closed.GetProperty("results").EnumerateArray().Select(r=>r.GetProperty("totalScore").GetInt32()).SequenceEqual(scores),"server verifies answer and exactly-once score");
            if(bothTimeout)Check(closed.GetProperty("results").EnumerateArray().All(r=>r.GetProperty("status").GetString()=="TimeOut"
                &&r.GetProperty("choiceId").ValueKind==JsonValueKind.Null),"timeout does not fabricate a submission");
            Check(pipeline.Http.Calls==generationCalls&&pipeline.Judge.Calls==executionCalls,"active rounds have no provider requests");
            var next=closed.GetProperty(number==fixture.Options.RoundCount?"matchResultAtUtc":"nextRoundStartsAtUtc").GetString()!;
            Check(DateTimeOffset.Parse(next)-DateTimeOffset.Parse(closed.GetProperty("closedAtUtc").GetString()!)==TimeSpan.FromSeconds(3),"three-second result presentation interval");
            await Advance(fixture,next);
        }
        var result=await a.Event("MatchFinished",d=>d.GetProperty("roomId").GetGuid()==room);
        var second=await b.Event("MatchFinished",d=>d.GetProperty("roomId").GetGuid()==room);
        var firstOutcome=scores[0]==scores[1]?"Draw":scores[0]>scores[1]?"Victory":"Defeat";
        var secondOutcome=firstOutcome=="Draw"?"Draw":firstOutcome=="Victory"?"Defeat":"Victory";
        Check(result.GetProperty("outcome").GetString()==firstOutcome&&second.GetProperty("outcome").GetString()==secondOutcome
            &&result.GetProperty("scoreboard").EnumerateArray().Select(s=>s.GetProperty("score").GetInt32()).SequenceEqual(scores),
            "personalized "+firstOutcome+"/"+secondOutcome+" and exact final scoreboard");
        return result;
    }
    public static async Task RunAsync()
    {
        assertions=0;methods.Clear();events.Clear();invocationMilliseconds.Clear();
        foreach(var (count,duration,strategy) in new[]{(5,40,"a"),(3,30,"b"),(1,5,"draw")})
        {
            var pipeline=new Pipeline();
            await using var fixture=await pipeline.Create(new(){Enabled=true,RoundCount=count,RoundDurationSeconds=duration});
            var partial=await fixture.Connect("partial",fixture.Token("partial",3600));
            var locked=await Init(partial);
            Check(Success(locked)&&!locked.GetProperty("data").GetProperty("isEligible").GetBoolean()
                &&Error(await Find(partial))=="NOT_ELIGIBLE","persisted certificate eligibility locks incomplete student");
            var a=await fixture.Connect("a",fixture.Token("a",3600));var b=await fixture.Connect("b",fixture.Token("b",3600));
            await Init(a);await Init(b);
            var queued=await Find(a);Check(Success(queued),"queue admission before explicit cancellation");
            Check(Success(await Call(a,"CancelSearch",new{requestId=Guid.NewGuid(),queueEntryId=queued.GetProperty("data").GetProperty("queueEntryId")})),"cancel search uses exact queue identity");
            await Match(fixture,pipeline,a,b,1,strategy,chat:count==5);
            await fixture.AssertLearningUnchanged();VerifyEvents(fixture);
        }
        await RepeatAndRecovery();
        await SessionLifecycle();
        await Capacity();
        Check(methods.SetEquals(replyFields.Keys),"all six approved methods exercised with actual serialized DTOs");
        Check(events.SetEquals(eventFields.Keys),"all eleven approved events received through actual SignalR clients");
        var ordered=invocationMilliseconds.Order().ToArray();
        Console.WriteLine("RESOURCE LocalInvocation "+JsonSerializer.Serialize(new{count=ordered.Length,p95Milliseconds=ordered[(int)Math.Ceiling(ordered.Length*.95)-1],maxMilliseconds=ordered[^1],
            note="Loopback clients and server in the same x64 process; fake providers, not hosting latency."}));
        Console.WriteLine($"Battle comprehensive integration checks passed: {assertions} assertions. Real local SignalR/JWT, disposable SQLite, no live providers.");
    }
    private static async Task RepeatAndRecovery()
    {
        var pipeline=new Pipeline();
        await using var fixture=await pipeline.Create(new(){Enabled=true,RoundCount=1,RoundDurationSeconds=5});
        var a=await fixture.Connect("a",fixture.Token("a",3600));var b=await fixture.Connect("b",fixture.Token("b",3600));await Init(a);await Init(b);
        var prior=new HashSet<Guid>();
        for(var cycle=1;cycle<=5;cycle++)
        {
            pipeline.FailGemini=cycle==2;
            pipeline.Judge.Run=(source,_)=>Task.FromResult(cycle==3?new Judge0ExecutionResult(Judge0ExecutionStatus.RuntimeError):
                new Judge0ExecutionResult(Judge0ExecutionStatus.Accepted,pipeline.Outputs[source]));
            var result=await Match(fixture,pipeline,a,b,cycle,"draw");
            Check(prior.Add(result.GetProperty("roomId").GetGuid()),"Play Again cycle "+cycle+" creates a distinct room");
            var due=fixture.Clock.GetTimestamp()+TimeSpan.FromSeconds(15).Ticks;
            await BattleFixture.Until(()=>fixture.Clock.HasTimerDue(due));fixture.Clock.Advance(TimeSpan.FromSeconds(15));
            await BattleFixture.Until(()=>fixture.Engine.Snapshot().Rooms==0);
            Check(fixture.Engine.Snapshot().Connections==2&&fixture.Dispatcher.ActiveConnections==2,"cycle "+cycle+" releases terminal room while preserving its connections");
        }
        Check(pipeline.Http.Calls==5&&pipeline.Judge.Calls==4,"one fresh request per match, outage fallback and later provider recovery");
        Check(fixture.Engine.Snapshot().BackgroundFailures==0,"repeated matches retain no background exception");
        await fixture.AssertLearningUnchanged();VerifyEvents(fixture);
    }
    private static async Task SessionLifecycle()
    {
        var pipeline=new Pipeline();
        await using(var fixture=await pipeline.Create())
        {
            var a=await fixture.Connect("a",fixture.Token("a",3600));var b=await fixture.Connect("b",fixture.Token("b",3600));await Init(a);await Init(b);
            await Find(a);await Find(b);var match=await a.Event("MatchFound");await a.Event("CountdownStarted");
            Check(Success(await Call(a,"LeaveBattle",new{requestId=Guid.NewGuid(),roomId=match.GetProperty("roomId")})),"real prepared countdown permits withdrawal");
            await b.Event("BattleCancelled");VerifyEvents(fixture);
        }
        pipeline=new();
        await using(var fixture=await pipeline.Create())
        {
            var a=await fixture.Connect("a",fixture.Token("a",300));await Init(a);await Find(a);
            var due=fixture.Clock.GetTimestamp()+TimeSpan.FromSeconds(20).Ticks;
            await BattleFixture.Until(()=>fixture.Clock.HasTimerDue(due));fixture.Clock.Advance(TimeSpan.FromSeconds(20));
            var ending=await a.Event("SessionEnding");await Advance(fixture,ending.GetProperty("closesAtUtc").GetString()!);
            await a.PhysicalClosed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Check(!a.LocallyStopped&&ending.GetProperty("reason").GetString()=="TokenExpiring","token-budget expiry physically ends real connection");
            VerifyEvents(fixture);
        }
    }
    private static async Task AddStudents(BattleHubFixture fixture,int count)
    {
        await using var scope=fixture.App.Services.CreateAsyncScope();
        var manager=scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var activities=await db.Activities.Select(a=>a.Id).ToArrayAsync();
        for(var i=0;i<count;i++)
        {
            var id="load"+i;var user=new ApplicationUser{Id=id,UserName=id+"@example.invalid",Email=id+"@example.invalid",FullName="Example Capacity "+i,EmailConfirmed=true};
            if(!(await manager.CreateAsync(user)).Succeeded||!(await manager.AddToRoleAsync(user,"User")).Succeeded)throw new InvalidOperationException("Isolated capacity identity failed.");
            fixture.Users.Add(id,user);
            db.UserActivityProgresses.AddRange(activities.Select(activity=>new UserActivityProgress{UserId=id,ActivityId=activity,CompletedAt=DateTimeOffset.UtcNow}));
            await db.SaveChangesAsync();
        }
    }
    private static async Task Capacity()
    {
        var stopwatch=Stopwatch.StartNew();using var process=Process.GetCurrentProcess();process.Refresh();var beforeCpu=process.TotalProcessorTime;
        var samples=new List<object>();long peak=0;
        void Sample(string step,BattleHubFixture? fixture=null)
        {
            process.Refresh();peak=Math.Max(peak,process.WorkingSet64);
            samples.Add(new{step,workingSetBytes=process.WorkingSet64,privateBytes=process.PrivateMemorySize64,managedBytes=GC.GetTotalMemory(false),
                state=fixture?.Engine.Snapshot(),dispatcherConnections=fixture?.Dispatcher.ActiveConnections,dispatcherWorkers=fixture?.Dispatcher.OutstandingWorkers,manualTimers=fixture?.Clock.ActiveTimers});
        }
        Sample("before");
        var pipeline=new Pipeline();
        await using(var fixture=await pipeline.Create())
        {
            await AddStudents(fixture,40);Sample("database-ready",fixture);
            var clients=new List<BattleWireClient>();
            for(var i=0;i<32;i++){var client=await fixture.Connect("load"+i,fixture.Token("load"+i,3600));clients.Add(client);Check(Success(await Init(client)),"initialized capacity student "+i);}
            Sample("32-initialized",fixture);
            for(var i=0;i<8;i++)Check(Success(await Find(clients[i])),"four-room admission "+i);
            foreach(var i in new[]{0,2,4,6})await clients[i].Event("CountdownStarted");
            Check(fixture.Engine.Snapshot().Rooms==4,"configured maximum four simultaneous rooms");
            Sample("four-prepared-rooms",fixture);
            for(var i=8;i<24;i++)Check(Success(await Find(clients[i])),"queue capacity admission "+i);
            Check(fixture.Engine.Snapshot().QueuedStudents==16&&Error(await Find(clients[24]))=="QUEUE_FULL","seventeenth queued student safely rejected");
            for(var i=32;i<40;i++)clients.Add(await fixture.Connect("load"+i,fixture.Token("load"+i,3600)));
            Check(fixture.Engine.Snapshot() is{Connections:40,InitializedConnections:32,Rooms:4,QueuedStudents:16},"32 initialized plus eight pending connections are bounded");
            Check(Error(await Init(clients[32]))=="ARENA_FULL","pending initialization cannot exceed initialized capacity");
            var rejected=false;
            try{var excess=await fixture.Connect("a",fixture.Token("a",3600));await excess.Closed.Task.WaitAsync(TimeSpan.FromSeconds(5));rejected=true;}
            catch(InvalidOperationException){rejected=true;}
            Check(rejected&&fixture.Engine.Snapshot().Connections==40,"forty-first real transport cannot retain coordinator capacity");
            Sample("queue-and-connection-limit",fixture);
            var queued=clients[8].Data("QueueStateChanged").First().GetProperty("queueEntryId");
            Check(Success(await Call(clients[8],"CancelSearch",new{requestId=Guid.NewGuid(),queueEntryId=queued})),"exit control remains available at full global capacity");
            Check(Success(await Find(clients[24])),"released queue slot is reusable");
            var firstRoom=clients[0].Data("MatchFound").Single().GetProperty("roomId");
            Check(Success(await Call(clients[0],"LeaveBattle",new{requestId=Guid.NewGuid(),roomId=firstRoom})),"full-capacity room can be cancelled");
            await clients[1].Event("BattleCancelled");
            var due=fixture.Clock.GetTimestamp()+TimeSpan.FromSeconds(15).Ticks;
            await BattleFixture.Until(()=>fixture.Clock.HasTimerDue(due));fixture.Clock.Advance(TimeSpan.FromSeconds(15));
            await clients[9].Event("MatchFound");await clients[9].Event("CountdownStarted");
            Check(fixture.Engine.Snapshot().Rooms==4&&fixture.Engine.Snapshot().QueuedStudents==14,"terminal retention expires and queued pair reuses a room");
            Sample("retention-and-reuse",fixture);
            await fixture.App.StopAsync();
            await BattleFixture.Until(()=>fixture.Engine.Snapshot() is{Connections:0,Rooms:0,QueuedStudents:0,RunningTasks:0}
                &&fixture.Dispatcher.ActiveConnections==0&&fixture.Dispatcher.OutstandingWorkers==0&&fixture.Clock.ActiveTimers==0);
            Check(fixture.Engine.Snapshot().BackgroundFailures==0&&fixture.Dispatcher.BackgroundFailures==0,"capacity shutdown cleans every task, timer, connection, room and sender");
            await using var scope=fixture.App.Services.CreateAsyncScope();var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Check(await db.UserActivityProgresses.CountAsync()==1125&&!await db.UserAchievements.AnyAsync()&&!await db.RefreshTokens.AnyAsync()
                &&!await db.UserLoginDays.AnyAsync(),"capacity workload preserves all isolated learning and authentication data");
            Sample("after-host-stop",fixture);VerifyEvents(fixture);
        }
        GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();Sample("after-dispose-full-gc");
        process.Refresh();
        Console.WriteLine("RESOURCE LocalCapacity "+JsonSerializer.Serialize(new{architecture=System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
            elapsedSeconds=stopwatch.Elapsed.TotalSeconds,cpuSeconds=(process.TotalProcessorTime-beforeCpu).TotalSeconds,peakSampledWorkingSetBytes=peak,
            samples,note="Bounded 40-client test. Client, server, SQLite and assertion data share one process. No IIS/MonsterASP/256MB claim."}));
    }
}

