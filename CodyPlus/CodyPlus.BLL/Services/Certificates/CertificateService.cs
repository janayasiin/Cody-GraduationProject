using CodyPlus.BLL.Services.Account;
using CodyPlus.BLL.Services.StudentProgress;
using CodyPlus.DAL.DTOs.Certificates;

namespace CodyPlus.BLL.Services.Certificates;

public sealed class CertificateService(IStudentProgressService progress, IAccountService accounts) : ICertificateService
{
    public async Task<CertificateResponse?> GetAsync(string userId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        cancellationToken.ThrowIfCancellationRequested();
        var account = await accounts.GetAsync(userId, cancellationToken);
        if (account.Status == AccountStatus.AccountNotFound) return null;
        if (account.Status != AccountStatus.Success || account.Account is null)
            throw new InvalidOperationException("The authenticated account could not be read.");

        // Student Progress validates the server-owned catalog and reads persisted completions.
        // Explicit counts prevent an empty catalog from passing All() vacuously.
        var summary = await progress.GetProgressAsync(userId, cancellationToken);
        return new CertificateResponse
        {
            StudentName = account.Account.FullName,
            IsEligible = summary.Stages.Count == 5 && summary.CompletedActivitiesCount == 25
                && summary.Stages.All(stage => stage.Activities.Count == 5
                    && stage.Activities.All(activity => activity.IsCompleted))
        };
    }
}
