using CodyPlus.BLL.Services.Certificates;
using CodyPlus.DAL.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace CodyPlus.BLL.Services.CodingBattle;

public sealed class BattleAccessService(UserManager<ApplicationUser> users, ICertificateService certificates, TimeProvider clock)
{
    public async Task<BattleAccess> CheckAsync(BattleConnectionTicket identity, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var user = await users.FindByIdAsync(identity.UserId);
        if (user is null || user.IsDeactivated || identity.ExpiresAt <= clock.GetUtcNow()
            || !string.Equals(await users.GetSecurityStampAsync(user), identity.SecurityStamp, StringComparison.Ordinal))
            return new(false, false, false, "");
        var hasRole = await users.IsInRoleAsync(user, "User");
        if (!hasRole) return new(true, false, false, user.FullName);
        var certificate = await certificates.GetAsync(user.Id, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return new(certificate is not null, true, certificate?.IsEligible == true, certificate?.StudentName ?? "");
    }
}

// The singleton owns only the scope factory. No DbContext/UserManager/CertificateService escapes a scope.
public sealed class ScopedBattleAccessChecks(IServiceScopeFactory scopes) : IBattleAccessChecks
{
    public async Task<BattleAccess> CheckAsync(BattleConnectionTicket identity, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<BattleAccessService>().CheckAsync(identity, cancellationToken);
    }
}

// Transport/lifetime boundary only; no scoped provider client escapes its preparation task.
// A late, non-cooperative preparation retains its scope until its actual task completes.
public sealed class ScopedBattleQuestionPreparer(IServiceScopeFactory scopes) : IBattleQuestionPreparer, IBattleFallbackPreparer
{
    public async Task<IReadOnlyList<BattlePreparedQuestion>> PrepareAsync(BattlePreparationRequest request, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IBattleQuestionPreparer>().PrepareAsync(request, cancellationToken);
    }
    public async Task<IReadOnlyList<BattlePreparedQuestion>> PrepareFallbackAsync(BattlePreparationRequest request, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        if (scope.ServiceProvider.GetRequiredService<IBattleQuestionPreparer>() is not IBattleFallbackPreparer fallback)
            throw new InvalidOperationException("Battle fallback preparation is unavailable.");
        return await fallback.PrepareFallbackAsync(request, cancellationToken);
    }
}
