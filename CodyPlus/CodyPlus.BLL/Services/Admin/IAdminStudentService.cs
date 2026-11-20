using CodyPlus.DAL.DTOs.Admin;

namespace CodyPlus.BLL.Services.Admin;

public interface IAdminStudentService
{
    Task<AdminStudentListResponse> ListAsync(AdminStudentPageRequest request, CancellationToken cancellationToken);
    Task<AdminStudentDetailsResponse?> GetAsync(string id, CancellationToken cancellationToken);
    Task<(bool Created, bool Duplicate, bool ActivationEmailSent, string? StudentId, bool PasswordPolicyFailed)> CreateAsync(AdminCreateStudentRequest request, CancellationToken cancellationToken);
    Task<(bool Updated, bool Duplicate, bool EmailPending)> UpdateAsync(string id, AdminUpdateStudentRequest request, CancellationToken cancellationToken);
    Task<bool> ConfirmEmailChangeAsync(string id, string token, CancellationToken cancellationToken);
    Task<AdminActivationStatus> ResendActivationAsync(string id, CancellationToken cancellationToken);
    Task<bool> DeactivateAsync(string id, CancellationToken cancellationToken);
    Task<bool> ReactivateAsync(string id, CancellationToken cancellationToken);
}

public enum AdminActivationStatus
{
    Sent,
    DeliveryFailed,
    NotFound,
    AlreadyConfirmed
}
