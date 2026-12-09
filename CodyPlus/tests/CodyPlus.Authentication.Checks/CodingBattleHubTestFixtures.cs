using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CodyPlus.BLL.Services.Account;
using CodyPlus.BLL.Services.Achievements;
using CodyPlus.BLL.Services.Authentication;
using CodyPlus.BLL.Services.Certificates;
using CodyPlus.BLL.Services.CodingBattle;
using CodyPlus.BLL.Services.StudentProgress;
using CodyPlus.DAL.Data;
using CodyPlus.DAL.Models;
using CodyPlus.DAL.SeedData;
using CodyPlus.PL.Extensions;
using CodyPlus.PL.Hubs;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

internal sealed class BattleHubFixture : IAsyncDisposable
{
    public readonly BattleManualTime Clock = new();
    public readonly BattleManualTime AuthenticationClock = new();
    public readonly BattleAuthenticationDatabaseProbe AuthenticationDatabase = new();
    public Func<HttpContext, Task<bool>>? NegotiationOverride;
    public readonly BattleFakePreparation Preparation = new();
    public readonly BattleAccessBarrier AccessBarrier = new();
    public readonly List<BattleWireClient> Clients = [];
    public readonly ConcurrentQueue<string> Logs = new();
    public readonly ConcurrentQueue<string> RequestUrls = new();
    public readonly ConcurrentQueue<string> RequestAdmissions = new();
    public int ActiveTransportPolls;
    public readonly Dictionary<string, ApplicationUser> Users = [];
    public BattleOptions Options { get; }
    public WebApplication App { get; private set; } = null!;
    public HttpClient Http { get; private set; } = null!;
    public BattleCoordinator Engine => App.Services.GetRequiredService<BattleCoordinator>();
    public BattleEventDispatcher Dispatcher => App.Services.GetRequiredService<BattleEventDispatcher>();
    private readonly string file = Path.Combine(Path.GetTempPath(), "CodyBattle-" + Guid.NewGuid().ToString("N") + ".db");
    private readonly string key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    private readonly string battleKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    private bool started;
    public static async Task<BattleHubFixture> Create(BattleOptions? options = null, bool withPreparer = true,
        Action<IServiceCollection,IConfiguration>? configure = null)
    {
        var fixture = new BattleHubFixture(options ?? new() { Enabled = true });
        try { await fixture.Start(withPreparer,configure); return fixture; }
        catch { await fixture.DisposeAsync(); throw; }
    }
    private BattleHubFixture(BattleOptions options) { Options = options; }
    private async Task Start(bool withPreparer,Action<IServiceCollection,IConfiguration>? configure)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing", Args = [] });
        builder.Configuration.Sources.Clear();
        var values = new Dictionary<string, string?>
        { ["Jwt:Key"] = key, ["Jwt:Issuer"] = "BattleHubChecks", ["Jwt:Audience"] = "BattleHubChecks",
          ["CodingBattle:Authentication:SigningKey"] = battleKey };
        foreach (var property in typeof(BattleOptions).GetProperties().Where(p => p.CanWrite))
            values["CodingBattle:" + property.Name] = Convert.ToString(property.GetValue(Options), System.Globalization.CultureInfo.InvariantCulture);
        builder.Configuration.AddInMemoryCollection(values);
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new BattleCapturedLogger(Logs));
        builder.Host.UseDefaultServiceProvider(options => { options.ValidateScopes = true; options.ValidateOnBuild = true; });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddDbContext<ApplicationDbContext>(o => o.UseSqlite("Data Source=" + file).AddInterceptors(AuthenticationDatabase));
        builder.Services.AddIdentityServices(); builder.Services.AddRepositories();
        LessonVideoTestFixtures.Register(builder.Services);
        builder.Services.AddScoped<StudentProgressService>();
        builder.Services.AddScoped<IAchievementService, AchievementService>();
        builder.Services.AddScoped<IStudentProgressService, AchievementProgressService>();
        builder.Services.AddScoped<IAccountService, AccountService>();
        builder.Services.AddScoped<ICertificateService, CertificateService>();
        builder.Services.AddSingleton<TimeProvider>(Clock);
        builder.Services.AddSingleton(new BattleAuthenticationClock(AuthenticationClock));
        if (withPreparer) builder.Services.AddSingleton<IBattleQuestionPreparer>(Preparation);
        builder.Services.AddJwtAuthentication(builder.Configuration);
        builder.Services.AddFrontendCors();
        builder.Services.AddRateLimiter(_ => { });
        builder.Services.AddControllers().AddApplicationPart(typeof(CodyPlus.PL.Controllers.CodingBattleTokensController).Assembly);
        builder.Services.AddCodingBattle(builder.Configuration);
        if(!withPreparer && configure is null)
            Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.RemoveAll<IBattleQuestionPreparer>(builder.Services);
        if(!withPreparer)
        {
            builder.Services.AddSingleton(BattleProviderData.FallbackBank()); // Mocked verification; never used by production DI.
            builder.Services.AddHttpClient(CodingBattleQuestionExtensions.GeminiClientName)
                .ConfigurePrimaryHttpMessageHandler(()=>new BattleDenyExternalHandler());
            builder.Services.AddHttpClient(nameof(CodyPlus.BLL.Services.CodingChallenges.IJudge0Client))
                .ConfigurePrimaryHttpMessageHandler(()=>new BattleDenyExternalHandler());
        }
        configure?.Invoke(builder.Services,builder.Configuration);
        if (Options.Enabled) builder.Services.AddSingleton<IBattleAccessChecks>(provider =>
            new BattleDelayedAccess(new ScopedBattleAccessChecks(provider.GetRequiredService<IServiceScopeFactory>()), AccessBarrier));
        App = builder.Build();
        await using (var scope = App.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.EnsureCreatedAsync();
            await StageSeedData.SeedAsync(db); await ActivitySeedData.SeedAsync(db);
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            await roles.CreateAsync(new IdentityRole("User")); await roles.CreateAsync(new IdentityRole("Admin"));
            var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            foreach (var id in new[] { "a", "b", "c", "d", "partial", "admin", "inactive" })
            {
                var user = new ApplicationUser { Id = id, Email = id + "@example.invalid", UserName = id + "@example.invalid",
                    FullName = "Example " + id, EmailConfirmed = true, IsDeactivated = id == "inactive" };
                if (!(await manager.CreateAsync(user)).Succeeded || !(await manager.AddToRoleAsync(user, id == "admin" ? "Admin" : "User")).Succeeded)
                    throw new InvalidOperationException("Isolated Battle identity creation failed.");
                Users[id] = user;
                if (id is not ("partial" or "admin"))
                    db.UserActivityProgresses.AddRange((await db.Activities.ToListAsync()).Select(activity => new UserActivityProgress
                    { UserId = id, ActivityId = activity.Id, CompletedAt = DateTimeOffset.UtcNow }));
            }
            await db.SaveChangesAsync();
        }
        Clock.AdjustUtc(DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()) - Clock.GetUtcNow());
        App.Use(async (context, next) =>
        {
            RequestUrls.Enqueue(context.Request.Path + context.Request.QueryString);
            var request = next(context);
            RequestAdmissions.Enqueue(context.Request.Method + " " + context.Request.Path + context.Request.QueryString);
            BattleTestSignals.Pulse();
            try { await request; } finally { BattleTestSignals.Pulse(); }
        });
        App.UseRouting(); App.UseCors(CorsExtensions.FrontendPolicy);
        App.UseCodingBattleSecurity();
        App.UseRateLimiter(); App.UseAuthentication(); App.UseAuthorization();
        App.Use(async (context,next) =>
        {
            if (context.Request.Path == CodingBattleHub.Route + "/negotiate" && NegotiationOverride is { } handler && await handler(context)) return;
            var poll=context.Request.Path==CodingBattleHub.Route&&HttpMethods.IsGet(context.Request.Method);
            if(poll){Interlocked.Increment(ref ActiveTransportPolls);BattleTestSignals.Pulse();}
            try{await next(context);}
            finally{if(poll){Interlocked.Decrement(ref ActiveTransportPolls);BattleTestSignals.Pulse();}}
        });
        App.MapControllers();
        App.MapCodingBattle();
        App.MapGet("/api/battle-test/protected", (ClaimsPrincipal user) => new { id = user.FindFirst("sub")!.Value }).RequireAuthorization();
        await App.StartAsync();
        started = true;
        Http = new HttpClient { BaseAddress = new Uri(App.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
        if (Options.Enabled) BattleFixture.Observe(Engine);
    }
    public string ApplicationToken(string id, int lifetime = 600, string? stamp = null, bool wrongKey = false)
    {
        var claims = new[] { new Claim("sub", id), new Claim("sst", stamp ?? Users[id].SecurityStamp!),
            new Claim("role", id == "admin" ? "Admin" : "User") };
        var token = new JwtSecurityToken("BattleHubChecks", "BattleHubChecks", claims,
            expires: Clock.GetUtcNow().AddSeconds(lifetime).UtcDateTime,
            signingCredentials: new(new SymmetricSecurityKey(wrongKey ? RandomNumberGenerator.GetBytes(32) : Convert.FromBase64String(key)), SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
    public string IssuedApplicationToken(string id) => new TokenService(Microsoft.Extensions.Options.Options.Create(new JwtOptions
        { Key=key, Issuer="BattleHubChecks", Audience="BattleHubChecks" }))
        .CreateAccessToken(Users[id],new[]{id=="admin"?"Admin":"User"}).AccessToken;
    // Short-lived synthetic credentials exercise transport boundaries independently of issuance.
    // Issuance itself is tested through the real controller in CodingBattleTokenChecks.
    public string Token(string id, int lifetime = 400, string? stamp = null, bool wrongKey = false)
    {
        if (!Options.Enabled) return ApplicationToken(id, lifetime, stamp, wrongKey);
        var expires = DateTimeOffset.FromUnixTimeSeconds(Clock.GetUtcNow().AddSeconds(Math.Min(lifetime, 400)).ToUnixTimeSeconds());
        var jti = Guid.NewGuid().ToString("N");
        if (lifetime > 0 && !wrongKey && !App.Services.GetRequiredService<BattleTokenRegistry>().TryIssue(jti, id, expires))
            throw new InvalidOperationException("Test Battle credential registry admission failed.");
        var claims = new[] { new Claim("sub", id), new Claim("sst", stamp ?? Users[id].SecurityStamp!),
            new Claim("role", id == "admin" ? "Admin" : "User"), new Claim("jti", jti), new Claim("token_use", BattleTokenOptions.Purpose) };
        var jwt = new JwtSecurityToken("BattleHubChecks", BattleTokenOptions.Audience, claims,
            expires: expires.UtcDateTime,
            signingCredentials: new(new SymmetricSecurityKey(wrongKey ? RandomNumberGenerator.GetBytes(32) : Convert.FromBase64String(battleKey)), SecurityAlgorithms.HmacSha256));
        jwt.Header["typ"] = BattleTokenOptions.TokenType;
        return new JwtSecurityTokenHandler().WriteToken(jwt);
    }
    public async Task<HttpResponseMessage> Negotiate(string? token, string? origin = "http://localhost:5173")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, CodingBattleHub.Route + "/negotiate?negotiateVersion=1");
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (origin is not null) request.Headers.Add("Origin", origin);
        return await Http.SendAsync(request);
    }
    public async Task<BattleWireClient> Connect(string id, string? token = null, bool negotiate = true, string? origin = "http://localhost:5173", string transport = "LongPolling")
    {
        var client = await BattleWireClient.Connect(this, token ?? Token(id), negotiate, origin, transport);
        Clients.Add(client); return client;
    }
    public async Task Change(string id, Action<ApplicationUser>? update = null, bool removeCompletion = false, bool removeRole = false)
    {
        await using var scope = App.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var user = await db.Users.SingleAsync(u => u.Id == id);
        update?.Invoke(user);
        if (removeCompletion) db.UserActivityProgresses.Remove(await db.UserActivityProgresses.FirstAsync(p => p.UserId == id));
        if (removeRole) { var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>(); await manager.RemoveFromRoleAsync(user, "User"); }
        await db.SaveChangesAsync();
    }
    public async Task AssertLearningUnchanged()
    {
        await using var scope = App.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        CodingBattleHubChecks.Check(await db.UserActivityProgresses.CountAsync() == 125 && !await db.UserAchievements.AnyAsync()
            && !await db.UserLoginDays.AnyAsync() && !await db.RefreshTokens.AnyAsync(), "Battle performs no learning/session/achievement writes");
    }
    public async ValueTask DisposeAsync()
    {
        foreach (var client in Clients) await client.DisposeAsync();
        Http?.Dispose();
        if (App is not null)
        {
            try
            {
                await App.StopAsync().WaitAsync(TimeSpan.FromSeconds(15));
                if (started && Options.Enabled && App.Services.GetService<BattleCoordinator>() is { } engine)
                {
                    await BattleFixture.Until(() => engine.Snapshot() is { Connections: 0, Rooms: 0, RunningTasks: 0 });
                    CodingBattleHubChecks.Check(engine.Snapshot().BackgroundFailures==0&&Dispatcher.BackgroundFailures==0
                        &&Dispatcher.OutstandingWorkers==0&&Dispatcher.ActiveConnections==0,
                        "fixture cleanup has no background failures or retained dispatcher workers");
                    var guard=App.Services.GetRequiredService<BattleAuthenticationGuard>();
                    await guard.WaitForCurrentWorkAsync().WaitAsync(TimeSpan.FromSeconds(10));
                    CodingBattleHubChecks.Check(guard.BackgroundFailures==0&&guard.OutstandingWork==0&&AuthenticationClock.ActiveTimers==0,
                        "authentication work, scopes and deadline timers clean up without background failures");
                    BattleFixture.Forget(engine);
                }
            }
            finally { await App.DisposeAsync(); }
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var path in new[] { file, file + "-wal", file + "-shm" }) if (File.Exists(path)) File.Delete(path);
    }
}
internal sealed class BattleCapturedLogger(ConcurrentQueue<string> messages) : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new Capture(messages);
    public void Dispose() { }
    private sealed class Capture(ConcurrentQueue<string> messages) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => messages.Enqueue(formatter(state, exception));
    }
}

internal sealed class BattleWireClient : IAsyncDisposable
{
    public readonly ClientWebSocket Socket = new();
    public readonly ConcurrentQueue<(string Name, JsonElement Envelope)> Events = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> calls = new();
    private readonly SemaphoreSlim sender = new(1);
    private readonly TaskCompletionSource handshake = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public readonly TaskCompletionSource Closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public readonly TaskCompletionSource PhysicalClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool LocallyStopped { get; private set; }
    private Task reader = Task.CompletedTask;
    private int nextId;
    private string? pauseAtReply;
    private string pending = "";
    private BattleHttpTransport? fallback;
    private readonly object signalGate = new();
    private TaskCompletionSource changed = NewSignal();
    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    public string? ConnectionId { get; private set; }
    public string? ConnectionToken { get; private set; }
    public static async Task<BattleWireClient> Connect(BattleHubFixture fixture, string token, bool negotiate,
        string? origin, string transport = "LongPolling", string? negotiateToken = null)
    {
        var client = new BattleWireClient();
        try
        {
            string? connectionToken = null;
            if (negotiate || transport != "WebSockets")
            {
                using var response = await fixture.Negotiate(negotiateToken ?? token, origin);
                if (!response.IsSuccessStatusCode) throw new InvalidOperationException("Battle negotiate rejected.");
                var json = await response.Content.ReadFromJsonAsync<JsonElement>();
                connectionToken = json.GetProperty("connectionToken").GetString();
                client.ConnectionToken = connectionToken;
                client.ConnectionId = json.GetProperty("connectionId").GetString();
            }
            if (transport != "WebSockets")
            {
                client.fallback = new(client, fixture.Http, token, connectionToken!, origin, transport);
                client.reader = client.fallback.Read();
                await client.fallback.Ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
            }
            else
            {
                if (origin is not null) client.Socket.Options.SetRequestHeader("Origin", origin);
                client.Socket.Options.SetRequestHeader("Authorization", "Bearer " + token);
                var path = CodingBattleHub.Route + (connectionToken is null ? "" : "?id=" + Uri.EscapeDataString(connectionToken));
                var uri = new UriBuilder(new Uri(fixture.Http.BaseAddress!, path)) { Scheme = "ws" }.Uri;
                await client.Socket.ConnectAsync(uri, CancellationToken.None);
                client.reader = client.Read();
            }
            await client.Send(new { protocol = "json", version = 1 });
            await client.handshake.Task.WaitAsync(TimeSpan.FromSeconds(10));
            return client;
        }
        catch
        {
            if (client.fallback is not null) await client.fallback.DisposeAsync();
            client.Socket.Abort(); client.Socket.Dispose();
            try { await client.reader; } catch { }
            throw new InvalidOperationException("Battle transport connection was rejected.");
        }
    }
    private async Task Send(object value)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value) + "\u001e");
        await sender.WaitAsync();
        try
        {
            if (fallback is null) await Socket.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
            else await fallback.Send(bytes);
        }
        finally { sender.Release(); }
    }
    public async Task<JsonElement> Invoke(string target, object request)
    {
        var id = Interlocked.Increment(ref nextId).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        calls[id] = completion;
        try
        {
            await Send(new { type = 1, invocationId = id, target, arguments = new[] { request } });
            return await completion.Task.WaitAsync(TimeSpan.FromSeconds(15));
        }
        finally { calls.TryRemove(id, out _); }
    }
    public Task PausePollingAfterNextInvocation()
    {
        pauseAtReply=(Volatile.Read(ref nextId)+1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return fallback!.ArmPause();
    }
    public void ResumePolling() { pauseAtReply=null; fallback?.Resume(); }
    private async Task Read()
    {
        var buffer = new byte[8192];
        try
        {
            while (Socket.State is WebSocketState.Open or WebSocketState.CloseSent)
            {
                using var message = new MemoryStream();
                WebSocketReceiveResult received;
                do
                {
                    received = await Socket.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);
                    if (received.MessageType == WebSocketMessageType.Close) { PhysicalClosed.TrySetResult(); return; }
                    message.Write(buffer, 0, received.Count);
                    if (message.Length > 262144) throw new InvalidOperationException("Oversized test frame.");
                } while (!received.EndOfMessage);
                _ = Accept(Encoding.UTF8.GetString(message.ToArray())); // keep receiving after type=7 until transport really closes
            }
        }
        catch (WebSocketException) { PhysicalClosed.TrySetResult(); }
        catch (Exception) { /* protocol failure is not evidence of physical termination */ }
        finally { EndTransport(); }
    }
    internal bool Accept(string payload)
    {
        pending += payload;
        int separator;
        while ((separator = pending.IndexOf('\u001e')) >= 0)
        {
            var text = pending[..separator]; pending = pending[(separator + 1)..];
            using var document = JsonDocument.Parse(text);
            var json = document.RootElement;
            if (!json.TryGetProperty("type", out var type))
            {
                if (json.TryGetProperty("error", out _)) throw new InvalidOperationException("Hub handshake rejected.");
                handshake.TrySetResult(); continue;
            }
            if (type.GetInt32() == 1)
            {
                Events.Enqueue((json.GetProperty("target").GetString()!, json.GetProperty("arguments")[0].Clone()));
                TaskCompletionSource old; lock (signalGate) { old = changed; changed = NewSignal(); } old.TrySetResult();
                BattleTestSignals.Pulse();
            }
            else if (type.GetInt32() == 3 && calls.TryGetValue(json.GetProperty("invocationId").GetString()!, out var call))
            {
                if(json.GetProperty("invocationId").GetString()==pauseAtReply)fallback?.Pause();
                if (json.TryGetProperty("error", out _)) call.TrySetException(new InvalidOperationException("Hub invocation failed."));
                else call.TrySetResult(json.GetProperty("result").Clone());
            }
            else if (type.GetInt32() == 7) return false;
        }
        return true;
    }
    internal void EndTransport()
    {
        handshake.TrySetException(new InvalidOperationException("Hub handshake/transport ended."));
        foreach (var call in calls.Values) call.TrySetException(new InvalidOperationException("Battle transport ended."));
        Closed.TrySetResult();
        TaskCompletionSource old; lock (signalGate) old = changed; old.TrySetResult();
        BattleTestSignals.Pulse();
    }
    public JsonElement[] Data(string name) => Events.Where(e => e.Name == name).Select(e => e.Envelope.GetProperty("data")).ToArray();
    public async Task<JsonElement> Event(string name, Func<JsonElement, bool>? predicate = null, int occurrence = 1)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (true)
        {
            Task pulse; lock (signalGate) pulse = changed.Task;
            var matching = Data(name).Where(data => predicate?.Invoke(data) ?? true).ToArray();
            if (matching.Length >= occurrence) return matching[occurrence - 1];
            if (Closed.Task.IsCompleted) throw new InvalidOperationException("Transport ended before event: " + name);
            await pulse.WaitAsync(timeout.Token);
        }
    }
    public async Task Disconnect()
    {
        LocallyStopped = true;
        if (fallback is not null) await fallback.Disconnect();
        else if (Socket.State == WebSocketState.Open) await Socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "test exit", CancellationToken.None);
        await Closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }
    public async ValueTask DisposeAsync()
    {
        LocallyStopped = true;
        if (fallback is not null) await fallback.DisposeAsync();
        Socket.Abort();
        try { await reader.WaitAsync(TimeSpan.FromSeconds(5)); } catch (TimeoutException) { }
        Socket.Dispose(); sender.Dispose();
    }
}
internal sealed class BattleHttpTransport(BattleWireClient client, HttpClient http, string token, string connectionToken,
    string? origin, string transport) : IAsyncDisposable
{
    private readonly CancellationTokenSource stop = new();
    public readonly TaskCompletionSource Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int disposed;
    private readonly object pauseGate=new();
    private TaskCompletionSource? resume,paused;
    public Task ArmPause() { lock(pauseGate){paused=new(TaskCreationOptions.RunContinuationsAsynchronously);return paused.Task;} }
    public void Pause() { lock(pauseGate)resume=new(TaskCreationOptions.RunContinuationsAsynchronously); }
    public void Resume() { TaskCompletionSource? prior;lock(pauseGate){prior=resume;resume=null;}prior?.TrySetResult(); }
    private async Task WaitIfPaused()
    {
        Task? wait;TaskCompletionSource? reached;
        lock(pauseGate){wait=resume?.Task;reached=paused;}
        if(wait is null)return;
        reached?.TrySetResult();await wait.WaitAsync(stop.Token);
    }
    private HttpRequestMessage Request(HttpMethod method)
    {
        var url = CodingBattleHub.Route + "?id=" + Uri.EscapeDataString(connectionToken);
        var query = transport == "ServerSentEvents" && method == HttpMethod.Get;
        var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (origin is not null) request.Headers.Add("Origin", origin);
        if (query) request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        return request;
    }
    public async Task Send(byte[] bytes)
    {
        using var request = Request(HttpMethod.Post); request.Content = new ByteArrayContent(bytes);
        using var response = await http.SendAsync(request, stop.Token);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException("Fallback send failed.");
    }
    public async Task Read()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                await WaitIfPaused();
                using var request = Request(HttpMethod.Get);
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop.Token);
                if (response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.NotFound or HttpStatusCode.Unauthorized)
                { client.PhysicalClosed.TrySetResult(); return; }
                if (!response.IsSuccessStatusCode) throw new InvalidOperationException("Fallback receive failed.");
                Ready.TrySetResult();
                if (transport == "LongPolling")
                {
                    _ = client.Accept(await response.Content.ReadAsStringAsync(stop.Token));
                }
                else
                {
                    using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(stop.Token));
                    while (await reader.ReadLineAsync(stop.Token) is { } line)
                        if (line.StartsWith("data: ", StringComparison.Ordinal)) _ = client.Accept(line[6..]);
                    client.PhysicalClosed.TrySetResult();
                    return;
                }
            }
        }
        catch (Exception) { /* observable closure; do not log credential-bearing URLs */ }
        finally { Ready.TrySetException(new InvalidOperationException("Fallback transport ended.")); client.EndTransport(); }
    }
    public async Task Disconnect()
    {
        using var request = Request(HttpMethod.Delete);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try { using var response = await http.SendAsync(request, deadline.Token); }
        catch (OperationCanceledException) { }
        catch (HttpRequestException) { /* The explicit host-shutdown test has already closed the local listener. */ }
        await stop.CancelAsync();
    }
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        await Disconnect();
    }
}

internal sealed class BattleAccessBarrier
{
    public Func<BattleConnectionTicket, CancellationToken, Task>? Before;
}
internal sealed class BattleDelayedAccess(IBattleAccessChecks realAccess, BattleAccessBarrier barrier) : IBattleAccessChecks
{
    public async Task<BattleAccess> CheckAsync(BattleConnectionTicket identity, CancellationToken token)
    {
        if (barrier.Before is { } before) await before(identity, token);
        return await realAccess.CheckAsync(identity, token); // never bypass real account/certificate validation
    }
}

internal sealed class BattleDenyExternalHandler : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        => throw new InvalidOperationException("External provider access is forbidden in offline tests.");
}
