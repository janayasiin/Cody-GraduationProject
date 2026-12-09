using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CodyPlus.BLL.Services.CodingBattle;
using CodyPlus.PL.Hubs;
using Microsoft.EntityFrameworkCore.Diagnostics;

// Observe actual EF queries; never replace the real account/role validation with a fake success.
internal sealed class BattleAuthenticationDatabaseProbe : DbCommandInterceptor
{
    public Func<CancellationToken, Task>? Before;
    public int Calls;
    public readonly System.Collections.Concurrent.ConcurrentQueue<string> Tables = new();
    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
        CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        if (Before is { } before)
        {
            Interlocked.Increment(ref Calls);
            Tables.Enqueue(command.CommandText.Contains("\"UserRoles\"",StringComparison.Ordinal)?"UserRoles":command.CommandText.Contains("\"Roles\"",StringComparison.Ordinal)?"Roles":command.CommandText.Contains("\"Users\"",StringComparison.Ordinal)?"Users":"Other");
            BattleTestSignals.Pulse();
            await before(cancellationToken);
        }
        return result;
    }
}

internal static class CodingBattleAuthenticationChecks
{
    private static int assertions;
    private static void Check(bool value, string label)
    { if (!value) throw new InvalidOperationException("FAIL Battle authentication guard: " + label); assertions++; Console.WriteLine("PASS Battle authentication guard: " + label); }
    private static async Task<HttpResponseMessage> Request(BattleHubFixture f, HttpMethod method, string path, string? token = null,
        string origin = "http://localhost:5173", CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(method,path);
        request.Headers.Add("Origin",origin);
        if (token is not null) request.Headers.Authorization = new("Bearer",token);
        return await f.Http.SendAsync(request,ct);
    }
    private static void Cors(HttpResponseMessage response, HttpStatusCode status)
    {
        Check(response.StatusCode == status, "expected HTTP " + (int)status+", observed "+(int)response.StatusCode);
        Check(response.Headers.TryGetValues("Access-Control-Allow-Origin",out var origins) && origins.Single() == "http://localhost:5173"
            && response.Headers.TryGetValues("Access-Control-Allow-Credentials",out var credentials) && credentials.Single() == "true",
            "allowed-origin CORS survives HTTP " + (int)status);
    }
    private static string Path(BattleWireClient client) => CodingBattleHub.Route + "?id=" + Uri.EscapeDataString(client.ConnectionToken!);
    private static Task<JsonElement> Init(BattleWireClient client) => client.Invoke("InitializeLobby",new{requestId=Guid.NewGuid()});
    private static async Task Pause(BattleHubFixture f,params BattleWireClient[] clients)
    {
        foreach(var client in clients)
        {
            var paused=client.PausePollingAfterNextInvocation();await Init(client);
            await paused.WaitAsync(TimeSpan.FromSeconds(10));
        }
        await Idle(f);
    }
    private static async Task Idle(BattleHubFixture f)
    {
        var guard=f.App.Services.GetRequiredService<BattleAuthenticationGuard>();
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        do { await guard.WaitForCurrentWorkAsync().WaitAsync(deadline.Token); } while(guard.OutstandingWork!=0);
    }
    public static async Task RunAsync()
    {
        assertions=0;
        await ProductionOrigin();
        await CorsAndAnonymous(); await IssuancePressureAndBounds(); await AuthenticationPressure(); await CleanupOnDatabaseFailure();
        await SaturatedCleanup();
        await NegotiationRaces(); await Diagnostics();
        Console.WriteLine($"Battle authentication guard checks passed: {assertions} assertions. Actual local Long Polling/EF queries, disposable SQLite, no live providers.");
    }
    private static async Task IssuancePressureAndBounds()
    {
        await using var f=await BattleHubFixture.Create();
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.AuthenticationDatabase.Before=_=>release.Task;
        var first=Request(f,HttpMethod.Post,"/api/coding-battle/token",f.ApplicationToken("a"));
        var second=Request(f,HttpMethod.Post,"/api/coding-battle/token",f.ApplicationToken("b"));
        var guard=f.App.Services.GetRequiredService<BattleAuthenticationGuard>();
        try
        {
            await BattleFixture.Until(()=>guard.OutstandingWork==2&&guard.ActiveDatabaseWork==1&&f.AuthenticationDatabase.Calls==1);
            using(var excess=await Request(f,HttpMethod.Post,"/api/coding-battle/token",f.ApplicationToken("c")))Cors(excess,HttpStatusCode.TooManyRequests);
            Check(f.AuthenticationDatabase.Calls==1,"issuance bounds database work before default REST authentication and signing");
            release.TrySetResult();
            using(var response=await first)Check(response.StatusCode==HttpStatusCode.OK,"first queued student issuance completes");
            using(var response=await second)Check(response.StatusCode==HttpStatusCode.OK,"second queued student issuance completes");
        }
        finally{release.TrySetResult();f.AuthenticationDatabase.Before=null;await Idle(f);}
        f.AuthenticationClock.Advance(TimeSpan.FromMinutes(1));
        for(var i=0;i<64;i++)Check(guard.AdmitIssuance("bounded-test-identity-"+i),"bounded signed-identity partition "+i);
        Check(!guard.AdmitIssuance("overflow")&&guard.IssuerPartitions==64,"unknown additional identities cannot grow limiter storage");
        f.AuthenticationClock.Advance(TimeSpan.FromMinutes(1));
        Check(guard.AdmitIssuance("new-window")&&guard.IssuerPartitions==1,"expired issuer windows are pruned and capacity recovers");
    }
    private static async Task ProductionOrigin()
    {
        await using var f=await BattleHubFixture.Create();
        var token=f.IssuedApplicationToken("a");
        foreach(var origin in new[]{"https://codyplus.runasp.net","http://localhost:5173"})
        {
            using var response=await Request(f,HttpMethod.Post,"/api/coding-battle/token",token,origin);
            Check(response.StatusCode==HttpStatusCode.OK,"real TokenService User token accepted from "+origin);
            Check((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("battleToken").GetString() is {Length:>0},"trusted origin still requires real account proof and issues dedicated credential");
        }
        foreach(var origin in new[]{"https://forbidden.example.invalid","https://codyplus.runasp.net.evil.example","http://codyplus.runasp.net"})
        {
            using var denied=await Request(f,HttpMethod.Post,"/api/coding-battle/token",token,origin);
            Check(denied.StatusCode==HttpStatusCode.Forbidden,"untrusted/lookalike/insecure origin remains forbidden");
        }
        using var anonymous=await Request(f,HttpMethod.Post,"/api/coding-battle/token",origin:"https://codyplus.runasp.net");
        Check(anonymous.StatusCode==HttpStatusCode.Unauthorized,"production origin does not bypass authentication");
        using var admin=await Request(f,HttpMethod.Post,"/api/coding-battle/token",f.IssuedApplicationToken("admin"),"https://codyplus.runasp.net");
        Check(admin.StatusCode==HttpStatusCode.Forbidden,"production origin does not bypass User role");
    }
    private static async Task CorsAndAnonymous()
    {
        await using var f=await BattleHubFixture.Create();
        f.AuthenticationDatabase.Before=_=>Task.CompletedTask;
        using(var unauthorized=await Request(f,HttpMethod.Post,CodingBattleHub.Route+"/negotiate?negotiateVersion=1")) Cors(unauthorized,HttpStatusCode.Unauthorized);
        for(var i=0;i<32;i++)
        {
            using var anonymous=await Request(f,HttpMethod.Post,"/api/coding-battle/token");
            Check(anonymous.StatusCode==HttpStatusCode.Unauthorized,"anonymous token ingress admitted without SQL "+i);
        }
        using(var limited=await Request(f,HttpMethod.Post,"/api/coding-battle/token")) Cors(limited,HttpStatusCode.TooManyRequests);
        Check(f.AuthenticationDatabase.Calls==0,"anonymous ingress and missing credentials perform no database queries");
        using(var student=await Request(f,HttpMethod.Post,"/api/coding-battle/token",f.ApplicationToken("a")))
        { Cors(student,HttpStatusCode.OK); Check((await student.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("battleToken").GetString() is {Length:>0},"anonymous exhaustion cannot spend student issuance permits"); }
        Console.WriteLine("SAFE AUTH QUERY COUNTS: "+f.AuthenticationDatabase.Calls+"; tables="+string.Join(",",f.AuthenticationDatabase.Tables));
        Check(f.AuthenticationDatabase.Calls==3&&f.AuthenticationDatabase.Tables.SequenceEqual(new[]{"Users","Roles","UserRoles"}),"issuance executes one user lookup plus Identity role/membership lookups, without duplicate account validation");
        var token=f.Token("b");
        using(var success=await f.Negotiate(token)) Cors(success,HttpStatusCode.OK);
        var calls=f.AuthenticationDatabase.Calls;
        using(var replay=await f.Negotiate(token)) Cors(replay,HttpStatusCode.Conflict);
        using(var wrongId=await Request(f,HttpMethod.Get,CodingBattleHub.Route+"?id=wrong",token)) Cors(wrongId,HttpStatusCode.NotFound);
        Check(f.AuthenticationDatabase.Calls==calls,"repeated negotiation and invalid transport ids are rejected before SQL");
        using(var denied=await Request(f,HttpMethod.Post,"/api/coding-battle/token",f.ApplicationToken("a"),"https://forbidden.example.invalid"))
            Check(denied.StatusCode==HttpStatusCode.Forbidden&&!denied.Headers.Contains("Access-Control-Allow-Origin"),"disallowed origin remains blocked");
        Check(f.App.Services.GetRequiredService<BattleAuthenticationGuard>().IssuerPartitions<=64,"issuer limiter partitions remain bounded");
    }
    private static async Task AuthenticationPressure()
    {
        await using var f=await BattleHubFixture.Create(new(){Enabled=true,MaxInitializedConnections=2,MaxPendingConnections=2});
        var aToken=f.Token("a"); var bToken=f.Token("b");
        var a=await f.Connect("a",aToken); var b=await f.Connect("b",bToken); await Init(a);await Init(b);
        await Pause(f,a,b);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.AuthenticationDatabase.Before=_=>release.Task; // intentionally non-cooperative SQL
        var tasks=Enumerable.Range(0,12).Select(_=>Request(f,HttpMethod.Post,Path(a),aToken)).ToArray();
        try
        {
            var guard=f.App.Services.GetRequiredService<BattleAuthenticationGuard>();
            await BattleFixture.Until(()=>guard.ActiveDatabaseWork==4&&guard.OutstandingWork==12&&f.AuthenticationDatabase.Calls==4);
            Check(f.AuthenticationDatabase.Calls==4,"twelve concurrent requests open at most four account queries");
            using(var overflow=await Request(f,HttpMethod.Get,Path(a),aToken)) Cors(overflow,HttpStatusCode.TooManyRequests);
            var cleanup=Request(f,HttpMethod.Delete,Path(b),bToken);
            await BattleFixture.Until(()=>guard.ActiveDatabaseWork==5&&f.AuthenticationDatabase.Calls==5);
            Check(f.AuthenticationDatabase.Calls==5,"DELETE owns a reserved database slot independent of ordinary authentication");
            release.TrySetResult();
            using(var response=await cleanup) Check(response.IsSuccessStatusCode,"legitimate owned cleanup proceeds under ordinary authentication pressure");
            foreach(var response in await Task.WhenAll(tasks)) response.Dispose();
            await Idle(f);
            f.AuthenticationDatabase.Before=null;
            a.ResumePolling();b.ResumePolling();
            Check((await Init(a)).GetProperty("success").GetBoolean(),"remaining player still operates after authentication pressure");
        }
        finally { release.TrySetResult(); f.AuthenticationDatabase.Before=null;a.ResumePolling();b.ResumePolling(); foreach(var task in tasks) try{(await task).Dispose();}catch{} }
    }
    private static async Task SaturatedCleanup()
    {
        foreach(var method in new[]{HttpMethod.Post,HttpMethod.Delete})
        {
            await using var f=await BattleHubFixture.Create(new(){Enabled=true,MaxInitializedConnections=2,MaxPendingConnections=2});
            var token=f.Token("a");var a=await f.Connect("a",token);await Init(a);
            await a.Invoke("FindOpponent",new{requestId=Guid.NewGuid()});await Pause(f,a);
            var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            f.AuthenticationDatabase.Before=_=>release.Task;
            var count=method==HttpMethod.Post?12:2;
            var pending=Enumerable.Range(0,count).Select(_=>Request(f,method,Path(a),token)).ToArray();
            try
            {
                var guard=f.App.Services.GetRequiredService<BattleAuthenticationGuard>();
                await BattleFixture.Until(()=>guard.OutstandingWork==count&&f.AuthenticationDatabase.Calls==(method==HttpMethod.Post?4:1));
                using(var rejected=await Request(f,method,Path(a),token))Cors(rejected,HttpStatusCode.TooManyRequests);
                await BattleFixture.Until(()=>f.Engine.Snapshot().Connections==0&&f.Engine.Snapshot().QueuedStudents==0);
                Check(true,method+" cannot trap owned participation when its entire authentication lane is saturated");
            }
            finally
            {
                release.TrySetResult();f.AuthenticationDatabase.Before=null;a.ResumePolling();
                foreach(var task in pending)try{(await task).Dispose();}catch{}
                await Idle(f);
            }
        }
    }
    private static async Task CleanupOnDatabaseFailure()
    {
        foreach(var operation in new[]{"CancelSearch","LeaveBattle","DELETE"})
        {
            await using var f=await BattleHubFixture.Create();
            var token=f.Token("a");var a=await f.Connect("a",token);await Init(a);
            var b=operation=="LeaveBattle"?await f.Connect("b"):null;
            if(b is not null)await Init(b);
            var find=await a.Invoke("FindOpponent",new{requestId=Guid.NewGuid()});
            if(b is not null){await b.Invoke("FindOpponent",new{requestId=Guid.NewGuid()});await a.Event("CountdownStarted");}
            if(b is null)await Pause(f,a);else await Pause(f,a,b);
            var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            f.AuthenticationDatabase.Before=_=>operation=="DELETE"?Task.FromException(new InvalidOperationException("sensitive-database-canary")):release.Task;
            using var request=new HttpRequestMessage(operation=="DELETE"?HttpMethod.Delete:HttpMethod.Post,Path(a));
            request.Headers.Authorization=new("Bearer",token);request.Headers.Add("Origin","http://localhost:5173");
            if(operation!="DELETE")request.Content=new StringContent(JsonSerializer.Serialize(new{type=1,invocationId="cleanup",target=operation,arguments=new[]{new{requestId=Guid.NewGuid()}}})+"\u001e");
            var admissionKey=request.Method.Method+" "+Path(a);
            var priorAdmissions=f.RequestAdmissions.Count(x=>x==admissionKey);
            var responseTask=f.Http.SendAsync(request);
            try
            {
                if(operation!="DELETE")
                {
                    var guard=f.App.Services.GetRequiredService<BattleAuthenticationGuard>();
                    await BattleFixture.Until(()=>f.RequestAdmissions.Count(x=>x==admissionKey)>priorAdmissions&&guard.ActiveDatabaseWork>0&&f.AuthenticationClock.ActiveTimers>0);
                    f.AuthenticationClock.Advance(TimeSpan.FromSeconds(3));
                }
                using var response=await responseTask.WaitAsync(TimeSpan.FromSeconds(10));Cors(response,HttpStatusCode.ServiceUnavailable);
                await BattleFixture.Until(()=>f.Engine.Snapshot().Connections==(b is null?0:1)&&f.Engine.Snapshot().QueuedStudents==0);
                Check(true,operation+" validation failure terminates only owned participation without waiting for SQL completion");
                if(operation!="DELETE")Check(f.App.Services.GetRequiredService<BattleAuthenticationGuard>().OutstandingWork>0,"late SQL remains tracked and owns its scope after request timeout");
                Check(f.Logs.All(x=>!x.Contains("sensitive-database-canary",StringComparison.Ordinal)&&!x.Contains(token,StringComparison.Ordinal)),"database failure diagnostics contain no credential or exception message");
            }
            finally { release.TrySetResult(); f.AuthenticationDatabase.Before=null;a.ResumePolling();b?.ResumePolling(); await Idle(f); }
        }
    }
    private static async Task NegotiationRaces()
    {
        await using var f=await BattleHubFixture.Create();
        var token=f.Token("a");var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.AuthenticationDatabase.Before=_=>release.Task;
        using var cancel=new CancellationTokenSource();
        var pending=Request(f,HttpMethod.Post,CodingBattleHub.Route+"/negotiate?negotiateVersion=1",token,ct:cancel.Token);
        await BattleFixture.Until(()=>f.AuthenticationDatabase.Calls==1);
        cancel.Cancel();try{using var response=await pending;}catch(OperationCanceledException){}
        release.TrySetResult();f.AuthenticationDatabase.Before=null;
        await Idle(f);
        using(var retry=await f.Negotiate(token))Check(retry.StatusCode==HttpStatusCode.Conflict,"cancelled negotiation is consumed and cannot resurrect on late SQL completion");
        Check(f.Engine.Snapshot().Connections==0,"cancelled negotiation creates no Hub state");
        var credential=f.Token("b");
        var connected=await f.Connect("b",credential);await Init(connected);
        await connected.Disconnect();
        using(var replay=await f.Negotiate(credential))Check(replay.StatusCode==HttpStatusCode.Conflict,"disconnected initialized credential remains consumed");
        // Cancellation of a verified pending negotiation wins over a delayed first poll.
        var initToken=f.Token("c");
        using var negotiated=await f.Negotiate(initToken);
        var body=await negotiated.Content.ReadFromJsonAsync<JsonElement>();
        var path=CodingBattleHub.Route+"?id="+Uri.EscapeDataString(body.GetProperty("connectionToken").GetString()!);
        var initRelease=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var initEntered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var seen=0;
        f.AuthenticationDatabase.Before=_=>
        {
            if(Interlocked.Increment(ref seen)!=1)return Task.CompletedTask;
            initEntered.TrySetResult();return initRelease.Task;
        };
        var firstPoll=Request(f,HttpMethod.Get,path,initToken);
        try
        {
            await initEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            using(var cancelled=await Request(f,HttpMethod.Delete,path,initToken))Check(cancelled.StatusCode==HttpStatusCode.Accepted,"owned DELETE atomically cancels delayed initialization");
            initRelease.TrySetResult();
            using(var poll=await firstPoll)Check(poll.StatusCode==HttpStatusCode.NotFound,"late first poll cannot initialize a cancelled connection");
            Check(f.Engine.Snapshot().Connections==0,"initialization race retains no coordinator connection");
        }
        finally{initRelease.TrySetResult();f.AuthenticationDatabase.Before=null;await Idle(f);}
        // Actual account invalidation while negotiation authentication is suspended.
        var changedToken=f.Token("d");var changedRelease=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var changedEntered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.AuthenticationDatabase.Before=_=>
        {
            if(!BattleAuthenticationLogScope.Active)return Task.CompletedTask;
            changedEntered.TrySetResult();return changedRelease.Task;
        };
        var changing=f.Negotiate(changedToken);
        try
        {
            await changedEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await f.Change("d",user=>user.SecurityStamp=Guid.NewGuid().ToString());
            changedRelease.TrySetResult();
            using(var response=await changing)Check(response.StatusCode==HttpStatusCode.Unauthorized,"security-stamp change during negotiation is rejected");
            Check(f.Engine.Snapshot().Connections==0,"invalidation race creates no Hub state");
        }
        finally{changedRelease.TrySetResult();f.AuthenticationDatabase.Before=null;await Idle(f);}
    }
    private static async Task Diagnostics()
    {
        await using var f=await BattleHubFixture.Create();
        var diagnostic=f.App.Services.GetRequiredService<BattleSecurityDiagnostics>();
        var ordinaryLogger=f.App.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Microsoft.EntityFrameworkCore.Query");
        Check(!ordinaryLogger.IsEnabled(LogLevel.Trace),"existing EF logging thresholds are not widened outside Battle authentication");
        ordinaryLogger.LogWarning("ordinary-database-diagnostic-canary");
        Check(f.Logs.Any(x=>x.Contains("ordinary-database-diagnostic-canary",StringComparison.Ordinal)),"ordinary REST/database diagnostics remain available");
        var variants=new[]{("shape",BattleSecurityReason.NegotiationShapeInvalid),("size",BattleSecurityReason.NegotiationOversized),("endpoint",BattleSecurityReason.NegotiationEndpointFailed)};
        foreach(var (variant,reason) in variants)
        {
            f.NegotiationOverride=async context=>
            {
                if(variant=="endpoint"){context.Response.StatusCode=503;return true;}
                await context.Response.WriteAsync(variant=="size"?new string('x',8193):"{bad-json-sensitive-canary");return true;
            };
            try{using var response=await f.Negotiate(f.Token("a"));}catch(HttpRequestException){}
            Check(diagnostic.Count(reason)==1,"sanitized negotiation diagnostic "+reason);
        }
        f.NegotiationOverride=null;
        for(var i=0;i<100;i++)diagnostic.Record(BattleSecurityReason.NegotiationFailed);
        Check(diagnostic.Count(BattleSecurityReason.NegotiationFailed)==100&&f.Logs.Count(x=>x.Contains("Coding Battle security:",StringComparison.Ordinal))<=16,
            "diagnostic counters and log volume are bounded independently of failure floods");
        Check(f.Logs.All(x=>!x.Contains("sensitive-canary",StringComparison.Ordinal)&&!x.Contains("Bearer ey",StringComparison.Ordinal)),"diagnostics expose reason codes only");
    }
}
