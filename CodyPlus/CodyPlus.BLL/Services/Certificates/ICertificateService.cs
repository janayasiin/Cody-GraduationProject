using CodyPlus.DAL.DTOs.Certificates;

namespace CodyPlus.BLL.Services.Certificates;

public interface ICertificateService
{
    Task<CertificateResponse?> GetAsync(string userId, CancellationToken cancellationToken = default);
}
