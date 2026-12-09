using System.Globalization;
using System.Security.Claims;
using CodyPlus.BLL.Services.CodingBattle;
using CodyPlus.DAL.DTOs.CodingBattle;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace CodyPlus.PL.Hubs;

[Authorize(AuthenticationSchemes = BattleTokenOptions.Scheme, Roles = "User")]
public sealed class CodingBattleHub(BattleCoordinator coordinator, BattleEventDispatcher dispatcher, TimeProvider clock,
    BattleTokenRegistry tokens) : Hub
{
    public const string Route = "/hubs/coding-battle";
    private static readonly object HandleKey = new();

    public override async Task OnConnectedAsync()
    {
        var caller = Context; // retain the public caller-context capability, never the transient Hub
        if (!BattleIdentity.TryTicket(caller.User, caller.ConnectionId, out var ticket)
            || ticket.ExpiresAt <= clock.GetUtcNow()) { caller.Abort(); return; }
        var tokenId = caller.User!.FindFirst("jti")!.Value;
        if (!tokens.TryBind(tokenId, ticket.UserId, caller.ConnectionId)) { caller.Abort(); return; }
        var handle = coordinator.RegisterConnection(ticket, caller.Abort, caller.ConnectionAborted);
        if (handle is null) { tokens.Burn(tokenId); caller.Abort(); return; }
        caller.Items[HandleKey] = handle;
        var engine = coordinator;
        if (!tokens.AttachInvalidation(tokenId, () => engine.RequestAccountInvalidation(handle), () => engine.RequestTransportAbort(handle)))
        { coordinator.RequestAccountInvalidation(handle); return; }
        if (!dispatcher.Register(caller.ConnectionId, handle.Generation, caller.ConnectionAborted))
        { coordinator.RequestTransportAbort(handle); return; }
        dispatcher.SetFailureHandler(caller.ConnectionId, handle.Generation, () => engine.RequestTransportAbort(handle));
        await base.OnConnectedAsync();
    }
    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        try
        {
            if (Context.Items.TryGetValue(HandleKey, out var value) && value is BattleConnectionHandle handle)
                await coordinator.DisconnectAsync(handle);
        }
        finally
        {
            if (Context.User?.FindFirst("jti")?.Value is { } tokenId) tokens.Burn(tokenId);
            if (Context.Items.TryGetValue(HandleKey, out var value) && value is BattleConnectionHandle handle)
                dispatcher.Remove(Context.ConnectionId, handle.Generation);
            await base.OnDisconnectedAsync(exception);
        }
    }
    private BattleConnectionHandle Handle => Context.Items.TryGetValue(HandleKey, out var value) && value is BattleConnectionHandle handle
        ? handle : throw new HubException("The Battle connection is unavailable.");
    private BattleReply<T> Invalid<T>() where T : class => new(Guid.Empty, false, null,
        new("INVALID_REQUEST", "The Battle operation could not be completed."), clock.GetUtcNow().UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
    public Task<BattleReply<BattleLobbyDto>> InitializeLobby(InitializeLobbyRequest? request)
        => request is null ? Task.FromResult(Invalid<BattleLobbyDto>()) : coordinator.InitializeLobbyAsync(Handle, request, Context.ConnectionAborted);
    public Task<BattleReply<QueueAdmissionDto>> FindOpponent(FindOpponentRequest? request)
        => request is null ? Task.FromResult(Invalid<QueueAdmissionDto>()) : coordinator.FindOpponentAsync(Handle, request, Context.ConnectionAborted);
    public Task<BattleReply<QueueCancellationDto>> CancelSearch(CancelSearchRequest? request)
        => request is null ? Task.FromResult(Invalid<QueueCancellationDto>()) : coordinator.CancelSearchAsync(Handle, request);
    public Task<BattleReply<AnswerReceiptDto>> SubmitAnswer(SubmitAnswerRequest? request)
        => request is null ? Task.FromResult(Invalid<AnswerReceiptDto>()) : coordinator.SubmitAnswerAsync(Handle, request, Context.ConnectionAborted);
    public Task<BattleReply<ChatReceiptDto>> SendChat(SendChatRequest? request)
        => request is null ? Task.FromResult(Invalid<ChatReceiptDto>()) : coordinator.SendChatAsync(Handle, request, Context.ConnectionAborted);
    public Task<BattleReply<LeaveBattleReceiptDto>> LeaveBattle(LeaveBattleRequest? request)
        => request is null ? Task.FromResult(Invalid<LeaveBattleReceiptDto>()) : coordinator.LeaveBattleAsync(Handle, request);
}

internal static class BattleIdentity
{
    internal static bool IsPath(PathString path) => path.StartsWithSegments(CodingBattleHub.Route);
    internal static bool TryTicket(ClaimsPrincipal? principal, string connectionId, out BattleConnectionTicket ticket)
    {
        ticket = null!;
        if (principal?.Identity?.IsAuthenticated != true) return false;
        var ids = principal.FindAll("sub").ToArray(); var stamps = principal.FindAll("sst").ToArray();
        var expirations = principal.FindAll("exp").ToArray();
        if (ids.Length != 1 || stamps.Length != 1 || expirations.Length != 1
            || string.IsNullOrWhiteSpace(ids[0].Value) || ids[0].Value.Length > 450
            || string.IsNullOrWhiteSpace(stamps[0].Value) || stamps[0].Value.Length > 1024
            || !long.TryParse(expirations[0].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)) return false;
        try { ticket = new(connectionId, ids[0].Value, DateTimeOffset.FromUnixTimeSeconds(seconds), stamps[0].Value); return true; }
        catch (ArgumentOutOfRangeException) { return false; }
    }
}
