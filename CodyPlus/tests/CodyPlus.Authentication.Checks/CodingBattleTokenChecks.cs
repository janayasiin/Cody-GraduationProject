using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using CodyPlus.BLL.Services.CodingBattle;
using CodyPlus.PL.Extensions;
using CodyPlus.PL.Hubs;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;

internal static class CodingBattleTokenChecks
{
    private static int assertions;
    private static void Check(bool value, string name)
    { if (!value) throw new InvalidOperationException("FAIL Battle token: " + name); assertions++; Console.WriteLine("PASS Battle token: " + name); }
    private static async Task<HttpResponseMessage> Request(BattleHubFixture f, HttpMethod method, string path, string? token)
    {
        using var request = new HttpRequestMessage(method, path);
        if (token is not null) request.Headers.Authorization = new("Bearer", token);
        request.Headers.Add("Origin", "http://localhost:5173");
        return await f.Http.SendAsync(request);
    }
    private static async Task<string> Issue(BattleHubFixture f, string id)
    {
        using var response = await Request(f, HttpMethod.Post, "/api/coding-battle/token", f.ApplicationToken(id));
        Check(response.StatusCode == HttpStatusCode.OK, "real token endpoint issues a User credential");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Check(body.EnumerateObject().Select(x => x.Name).Order().SequenceEqual(new[] { "battleToken", "expiresAt" }), "exact token response schema");
        Check(response.Headers.CacheControl?.NoStore == true && !response.Headers.Contains("Set-Cookie"), "token issuance is not cached and changes no cookies");
        return body.GetProperty("battleToken").GetString()!;
    }
    public static async Task RunAsync()
    {
        assertions = 0;
        await Registry(); Configuration();
        await IssuanceAndIsolation(); await BindingAndOwners(); await ExpirationAndLockedState();
        Console.WriteLine($"Battle token checks passed: {assertions} assertions. Isolated local Kestrel/SQLite, mocked questions; no external providers.");
    }
    private static async Task Registry()
    {
        var clock = new BattleManualTime(); var registry = new BattleTokenRegistry(clock);
        var expiry = clock.GetUtcNow().AddSeconds(400);
        Check(registry.TryIssue("single", "a", expiry), "bounded registry admits token");
        var races = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(() => registry.TryReserveNegotiation("single", "a"))));
        Check(races.Count(x => x) == 1, "concurrent negotiation reservation has exactly one winner");
        Check(registry.CompleteNegotiation("single", "a", "connection", "transport"), "negotiation binds transport identity");
        Check(registry.AuthorizeTransport("single", "a", "transport") && !registry.AuthorizeTransport("single", "b", "transport")
            && !registry.AuthorizeTransport("single", "a", "wrong"), "transport identity and owner both required");
        races = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(() => registry.TryBind("single", "a", "connection"))));
        Check(races.Count(x => x) == 1, "concurrent physical connection binding has exactly one winner");
        registry.Burn("single");
        Check(!registry.TryReserveNegotiation("single", "a") && !registry.AuthorizeTransport("single", "a", "transport"), "disconnect tombstone forbids token and transport replay");
        for (var i = 1; i < BattleTokenOptions.RegistryCapacity; i++) Check(registry.TryIssue("j" + i, "u" + i, expiry), "registry bounded entry " + i);
        Check(!registry.TryIssue("overflow", "other", expiry) && registry.RetainedCount == 64
            && !registry.TryReserveNegotiation("single", "a"), "full registry cannot evict unexpired replay evidence");
        clock.Advance(TimeSpan.FromSeconds(400));
        Check(registry.TryIssue("fresh", "a", clock.GetUtcNow().AddSeconds(400)) && registry.RetainedCount == 1, "expired records pruned without retaining unbounded state");
        Check(!new BattleTokenRegistry(clock).IsKnown("fresh", "a", clock.GetUtcNow().AddSeconds(400)), "process restart fails closed for old tokens");
        Check(!registry.TryIssue("long", "a", clock.GetUtcNow().AddSeconds(401)), "registry refuses longer than 400 seconds");
    }
    private static void Configuration()
    {
        var appKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        foreach (var invalid in new string?[] { null, "invalid", Convert.ToBase64String(new byte[16]), appKey })
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["CodingBattle:Enabled"] = "true", ["CodingBattle:Authentication:SigningKey"] = invalid,
              ["Jwt:Key"] = appKey, ["Jwt:Issuer"] = "test", ["Jwt:Audience"] = "app" }).Build();
            var failed = false; try { new ServiceCollection().AddCodingBattle(config); } catch (InvalidOperationException) { failed = true; }
            Check(failed, "enabled startup rejects absent, malformed, short or shared signing key");
        }
        new ServiceCollection().AddCodingBattle(new ConfigurationBuilder().Build());
        Check(true, "disabled startup needs no Battle signing key");
    }
    private static async Task IssuanceAndIsolation()
    {
        await using var f = await BattleHubFixture.Create();
        foreach (var (id, expected) in new[] { ("admin", HttpStatusCode.Forbidden), ("inactive", HttpStatusCode.Unauthorized) })
        { using var response = await Request(f, HttpMethod.Post, "/api/coding-battle/token", f.ApplicationToken(id)); Check(response.StatusCode == expected, id + " cannot obtain Battle credential"); }
        using (var anonymous = await Request(f, HttpMethod.Post, "/api/coding-battle/token", null)) Check(anonymous.StatusCode == HttpStatusCode.Unauthorized, "anonymous issuance denied");
        using (var near = await Request(f, HttpMethod.Post, "/api/coding-battle/token", f.ApplicationToken("a", 289)))
        { var json = await near.Content.ReadFromJsonAsync<JsonElement>(); Check(near.StatusCode == HttpStatusCode.Conflict && json.GetProperty("code").GetString() == "TOKEN_EXPIRING", "parent admission budget cannot be extended"); }
        using (var capped = await Request(f, HttpMethod.Post, "/api/coding-battle/token", f.ApplicationToken("a", 290)))
        { var json = await capped.Content.ReadFromJsonAsync<JsonElement>(); var jwt = new JwtSecurityTokenHandler().ReadJwtToken(json.GetProperty("battleToken").GetString()); Check(capped.StatusCode == HttpStatusCode.OK && jwt.ValidTo == f.Clock.GetUtcNow().AddSeconds(290).UtcDateTime, "Battle expiry capped by parent application token"); }
        var token = await Issue(f, "a");
        var parsed = new JwtSecurityTokenHandler().ReadJwtToken(token);
        Check(parsed.Header.Typ == BattleTokenOptions.TokenType && parsed.Audiences.Single() == BattleTokenOptions.Audience
            && parsed.Claims.Single(x => x.Type == "token_use").Value == BattleTokenOptions.Purpose
            && parsed.ValidTo == f.Clock.GetUtcNow().AddSeconds(400).UtcDateTime, "400-second separate type, purpose and audience");
        using (var app = await f.Negotiate(f.ApplicationToken("b"))) Check(app.StatusCode == HttpStatusCode.Unauthorized, "normal JWT cannot negotiate Hub");
        foreach (var path in new[] { "/api/battle-test/protected", "/api/certificates/me", "/api/student-progress/me", "/api/account/me" })
        { using var response = await Request(f, HttpMethod.Get, path, token); Check(response.StatusCode == HttpStatusCode.Unauthorized, "Battle JWT cannot authorize REST " + path); }
        using (var mint = await Request(f, HttpMethod.Post, "/api/coding-battle/token", token)) Check(mint.StatusCode == HttpStatusCode.Unauthorized, "Battle JWT cannot mint another token");
        using (var normal = await Request(f, HttpMethod.Get, "/api/certificates/me", f.ApplicationToken("a"))) Check(normal.StatusCode == HttpStatusCode.OK, "application JWT retains REST access");
        // Signed negative specimens isolate each validation predicate without contacting a provider.
        var credentials = f.App.Services.GetRequiredService<BattleTokenOptions>();
        foreach (var field in new[] { "type", "purpose", "audience", "issuer", "subject", "jti", "stamp", "expiration" })
        {
            var claims = parsed.Claims.Where(x => x.Type is not ("iss" or "aud" or "exp" or "nbf")).ToList();
            var name = field switch { "purpose" => "token_use", "subject" => "sub", "jti" => "jti", "stamp" => "sst", _ => "unused" };
            if (name != "unused") { claims.RemoveAll(x => x.Type == name); claims.Add(new(name, "invalid")); }
            var jwt = new JwtSecurityToken(field == "issuer" ? "invalid" : credentials.Issuer,
                field == "audience" ? "invalid" : BattleTokenOptions.Audience, claims,
                expires: field == "expiration" ? f.Clock.GetUtcNow().AddSeconds(-1).UtcDateTime : parsed.ValidTo,
                signingCredentials: new(credentials.Key, SecurityAlgorithms.HmacSha256));
            jwt.Header["typ"] = field == "type" ? "JWT" : BattleTokenOptions.TokenType;
            using var response = await f.Negotiate(new JwtSecurityTokenHandler().WriteToken(jwt));
            Check(response.StatusCode == HttpStatusCode.Unauthorized, "reject signed invalid " + field);
        }
        _ = await Issue(f, "a"); _ = await Issue(f, "a");
        using (var limited = await Request(f, HttpMethod.Post, "/api/coding-battle/token", f.ApplicationToken("a"))) Check(limited.StatusCode == HttpStatusCode.TooManyRequests, "per-user issuance is bounded");
        Check(f.Logs.All(x => !x.Contains(token, StringComparison.Ordinal)), "application logs contain no issued credential");
        await f.AssertLearningUnchanged();
    }
    private static async Task BindingAndOwners()
    {
        await using var f = await BattleHubFixture.Create();
        var token = await Issue(f, "a"); var other = await Issue(f, "b"); var sameUser = await Issue(f, "a");
        var a = await f.Connect("a", token); var init = await a.Invoke("InitializeLobby", new { requestId = Guid.NewGuid() });
        Check(init.GetProperty("success").GetBoolean(), "issued credential establishes real Long Polling Hub");
        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Post, HttpMethod.Delete })
            foreach (var intruder in new[] { other, sameUser, f.ApplicationToken("a") })
            {
                using var response = await Request(f, method, CodingBattleHub.Route + "?id=" + Uri.EscapeDataString(a.ConnectionToken!), intruder);
                Check(response.StatusCode == (intruder == other || intruder == sameUser ? HttpStatusCode.NotFound : HttpStatusCode.Unauthorized), "foreign token cannot " + method + " another transport");
            }
        Check((await a.Invoke("InitializeLobby", new { requestId = Guid.NewGuid() })).GetProperty("success").GetBoolean(), "foreign delete did not disturb connection owner");
        using (var replay = await f.Negotiate(token)) Check(replay.StatusCode == HttpStatusCode.Conflict, "bound token cannot renegotiate");
        var concurrent = await Issue(f, "c");
        var attempts = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => f.Negotiate(concurrent)));
        Check(attempts.Count(x => x.StatusCode == HttpStatusCode.OK) == 1 && attempts.Count(x => x.StatusCode == HttpStatusCode.Conflict) == 7, "real concurrent negotiation replay has one winner");
        var negotiation = await attempts.Single(x => x.StatusCode == HttpStatusCode.OK).Content.ReadFromJsonAsync<JsonElement>();
        Check(negotiation.GetProperty("availableTransports").EnumerateArray().Select(x => x.GetProperty("transport").GetString()).SequenceEqual(new[] { "LongPolling" }), "server advertises Long Polling only");
        foreach (var response in attempts) response.Dispose();
        var websocketRejected = false;
        try { await using var ws = await f.Connect("d", await Issue(f,"d"), transport:"WebSockets"); }
        catch (InvalidOperationException) { websocketRejected = true; }
        Check(websocketRejected,"actual valid-credential WebSocket connection is rejected");
        foreach (var accept in new[] { "text/event-stream", "application/json" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, CodingBattleHub.Route + "?id=" + Uri.EscapeDataString(a.ConnectionToken!) + (accept == "application/json" ? "&access_token=forbidden" : ""));
            request.Headers.Authorization = new("Bearer", token); request.Headers.Accept.Add(new(accept));
            using var response = await f.Http.SendAsync(request); Check(response.StatusCode == HttpStatusCode.BadRequest, "SSE and query authentication forbidden even with valid header");
        }
        await a.Disconnect();
        using (var replay = await f.Negotiate(token)) Check(replay.StatusCode == HttpStatusCode.Conflict, "disconnected token remains consumed");
        Check(f.Logs.All(x => !x.Contains(token, StringComparison.Ordinal) && !x.Contains(other, StringComparison.Ordinal)), "no token in application logs");
        Check(f.RequestUrls.All(x => !x.Contains(token, StringComparison.Ordinal) && !x.Contains(other, StringComparison.Ordinal)
            && !x.Contains(sameUser, StringComparison.Ordinal)), "real Long Polling and negotiation URLs contain no JWT");
    }
    private static async Task ExpirationAndLockedState()
    {
        await using (var f = await BattleHubFixture.Create())
        {
            var locked = await f.Connect("partial", await Issue(f, "partial"));
            var lobby = await locked.Invoke("InitializeLobby", new { requestId = Guid.NewGuid() });
            var find = await locked.Invoke("FindOpponent", new { requestId = Guid.NewGuid() });
            Check(!lobby.GetProperty("data").GetProperty("isEligible").GetBoolean() && find.GetProperty("error").GetProperty("code").GetString() == "NOT_ELIGIBLE", "issued token preserves locked lobby and authoritative eligibility");
            var token = await Issue(f, "a");
            f.Clock.Advance(TimeSpan.FromSeconds(400));
            using var expired = await f.Negotiate(token); Check(expired.StatusCode == HttpStatusCode.Unauthorized, "Battle expiration enforced without clock-skew extension");
        }
        await using (var disabled = await BattleHubFixture.Create(new()))
        {
            using var response = await Request(disabled, HttpMethod.Post, "/api/coding-battle/token", disabled.ApplicationToken("a"));
            Check(response.StatusCode == HttpStatusCode.ServiceUnavailable, "disabled token endpoint safely unavailable");
        }
    }
}
