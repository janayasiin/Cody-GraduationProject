using CodyPlus.BLL.Services.CodingBattle;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using System.Text.Json;

namespace CodyPlus.PL.Hubs;

internal static class BattleTransportSecurity
{
    internal static async Task Issue(HttpContext context, RequestDelegate next)
    {
        if (HttpMethods.IsOptions(context.Request.Method)) { await next(context); return; }
        var guard = context.RequestServices.GetRequiredService<BattleAuthenticationGuard>();
        context.Response.Headers.CacheControl = "no-store";
        if (!BattleRequestProof.TryRead(context, JwtBearerDefaults.AuthenticationScheme, out var principal))
        { context.Response.StatusCode = guard.AdmitAnonymous() ? 401 : 429; return; }
        if (!principal.IsInRole("User")) { context.Response.StatusCode = 403; return; }
        if (!guard.AdmitIssuance(principal.FindFirst("sub")!.Value)) { context.Response.StatusCode = 429; return; }
        var checkedAccount = await guard.CheckAsync(principal, BattleAuthenticationLane.Issuance, context.RequestAborted);
        if (checkedAccount.Error is not null)
        { context.Response.StatusCode = checkedAccount.Error switch { "UNAUTHORIZED" => 401, "FORBIDDEN" => 403, "BUSY" => 429, _ => 503 }; return; }
        BattleRequestProof.Set(context, checkedAccount.Account!);
        await next(context);
    }
    // Bind the opaque framework connection token to its issuing JWT, before any poll/send/delete.
    // Public SignalR APIs do not expose the connection manager to middleware. Capture only the
    // bounded negotiation response; never log or retain its raw transport token.
    internal static async Task Invoke(HttpContext context, RequestDelegate next)
    {
        if (HttpMethods.IsOptions(context.Request.Method)) { await next(context); return; }
        if (context.Request.Query.ContainsKey("access_token") || context.WebSockets.IsWebSocketRequest
            || context.Request.Headers.Accept.Any(x => x?.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase) == true))
        { context.Response.StatusCode = 400; return; }
        var path = context.Request.Path.Value;
        var negotiate = string.Equals(path, CodingBattleHub.Route + "/negotiate", StringComparison.OrdinalIgnoreCase);
        if (!negotiate && !string.Equals(path, CodingBattleHub.Route, StringComparison.OrdinalIgnoreCase))
        { context.Response.StatusCode = 404; return; }
        if (negotiate && (!HttpMethods.IsPost(context.Request.Method)
            || context.Request.Query["negotiateVersion"].Count != 1 || context.Request.Query["negotiateVersion"] != "1"))
        { context.Response.StatusCode = 400; return; }
        // Validate signatures/registry/ownership BEFORE admitting any database work. The named
        // authentication handler later revalidates the credential and requires this private proof.
        if (!BattleRequestProof.TryRead(context, BattleTokenOptions.Scheme, out var principal))
        { context.Response.StatusCode = 401; return; }
        var ids = principal.FindAll("jti").ToArray(); var purposes = principal.FindAll("token_use").ToArray();
        if (!BattleIdentity.TryTicket(principal, "transport-proof", out var ticket)
            || ids.Length != 1 || !Guid.TryParseExact(ids[0].Value, "N", out _)
            || purposes.Length != 1 || purposes[0].Value != BattleTokenOptions.Purpose)
        { context.Response.StatusCode = 401; return; }
        var id = ids[0].Value; var userId = ticket.UserId;
        var registry = context.RequestServices.GetRequiredService<BattleTokenRegistry>();
        if (!registry.IsKnown(id, userId, ticket.ExpiresAt)) { context.Response.StatusCode = 401; return; }
        if (!principal.IsInRole("User")) { context.Response.StatusCode = 403; return; }
        var diagnostics = context.RequestServices.GetRequiredService<BattleSecurityDiagnostics>();
        var cleanup = HttpMethods.IsDelete(context.Request.Method);
        var transportId = context.Request.Query["id"];
        context.Response.Headers.CacheControl = "no-store";
        if (!negotiate)
        {
            if (transportId.Count != 1 || !registry.AuthorizeTransport(id, userId, transportId[0] ?? ""))
            { context.Response.StatusCode = 404; return; }
            if (!cleanup && !registry.AdmitTransportRequest(id, userId))
            {
                if (HttpMethods.IsPost(context.Request.Method)) registry.Disconnect(id);
                context.Response.StatusCode = 429; return;
            }
        }
        else if (!registry.TryReserveNegotiation(id, userId)) { context.Response.StatusCode = 409; return; }
        try
        {
            var guard = context.RequestServices.GetRequiredService<BattleAuthenticationGuard>();
            var account = await guard.CheckAsync(principal, cleanup ? BattleAuthenticationLane.Cleanup : BattleAuthenticationLane.Transport, context.RequestAborted);
            if (account.Error is not null)
            {
                // Only a signature-verified, registry-owned request reaches here. Fail closed:
                // no business handler executes on failed validation, and owned cleanup cannot
                // wait indefinitely behind database I/O or ordinary authentication pressure.
                if (!negotiate && (cleanup || HttpMethods.IsPost(context.Request.Method) || account.Error != "BUSY"))
                {
                    if (account.Error is "UNAUTHORIZED" or "FORBIDDEN") registry.InvalidateAccount(id);
                    else registry.Disconnect(id);
                }
                if (negotiate) registry.Burn(id);
                context.Response.StatusCode = account.Error is "UNAUTHORIZED" or "FORBIDDEN" ? 401 : account.Error == "BUSY" ? 429 : 503;
                return;
            }
            BattleRequestProof.Set(context, account.Account!);
            if (!negotiate)
            {
                if (!registry.AuthorizeTransport(id, userId, transportId[0]!)) { context.Response.StatusCode = 404; return; }
                // SignalR cannot DELETE an unstarted transport. Consume the owned pending
                // negotiation here so a late first poll cannot initialize after cancellation.
                if (cleanup && registry.CancelNegotiated(id, userId)) { context.Response.StatusCode = 202; return; }
                await next(context); return;
            }
            if (!registry.IsNegotiating(id, userId))
            { diagnostics.Record(BattleSecurityReason.NegotiationBindingFailed); context.Response.StatusCode = 409; return; }
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            if (negotiate) { registry.Burn(id); diagnostics.Record(BattleSecurityReason.NegotiationCancelled); }
            else registry.Disconnect(id);
            throw;
        }
        var output = context.Response.Body;
        using var buffer = new NegotiationBuffer();
        var completed = false;
        try
        {
            context.Response.Body = buffer;
            await next(context);
            if (context.Response.StatusCode != 200) { diagnostics.Record(BattleSecurityReason.NegotiationEndpointFailed); return; }
            using var document = JsonDocument.Parse(buffer.ToArray());
            var root = document.RootElement;
            completed = registry.CompleteNegotiation(id, userId,
                root.GetProperty("connectionId").GetString()!, root.GetProperty("connectionToken").GetString()!);
            if (!completed) { diagnostics.Record(BattleSecurityReason.NegotiationBindingFailed); context.Abort(); return; }
            buffer.Position = 0;
            await buffer.CopyToAsync(output, context.RequestAborted);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        { diagnostics.Record(BattleSecurityReason.NegotiationCancelled); throw; }
        catch (NegotiationSizeException) { diagnostics.Record(BattleSecurityReason.NegotiationOversized); context.Abort(); }
        catch (JsonException) { diagnostics.Record(BattleSecurityReason.NegotiationShapeInvalid); context.Abort(); }
        catch (KeyNotFoundException) { diagnostics.Record(BattleSecurityReason.NegotiationShapeInvalid); context.Abort(); }
        catch (InvalidOperationException) { diagnostics.Record(BattleSecurityReason.NegotiationShapeInvalid); context.Abort(); }
        catch (IOException) { diagnostics.Record(BattleSecurityReason.NegotiationIoFailed); context.Abort(); }
        catch (Exception) { diagnostics.Record(BattleSecurityReason.NegotiationFailed); context.Abort(); }
        finally
        {
            context.Response.Body = output;
            if (!completed) registry.Burn(id);
        }
    }
    private sealed class NegotiationSizeException : IOException { }
    private sealed class NegotiationBuffer : MemoryStream
    {
        private void Check(int count) { if (Position + count > 8192) throw new NegotiationSizeException(); }
        public override void Write(byte[] buffer, int offset, int count) { Check(count); base.Write(buffer, offset, count); }
        public override void Write(ReadOnlySpan<byte> buffer) { Check(buffer.Length); base.Write(buffer); }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        { Check(buffer.Length); return base.WriteAsync(buffer, cancellationToken); }
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        { Check(count); return base.WriteAsync(buffer, offset, count, cancellationToken); }
    }
}
