using CodyPlus.DAL.DTOs.Admin;

namespace CodyPlus.BLL.Services.Admin;

public interface IAdminDashboardService
{
    Task<AdminDashboardResponse> GetAsync(CancellationToken cancellationToken = default);
}
