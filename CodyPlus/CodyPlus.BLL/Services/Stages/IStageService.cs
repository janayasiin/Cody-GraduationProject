using CodyPlus.DAL.DTOs.Stages;

namespace CodyPlus.BLL.Services.Stages;

public interface IStageService
{
    Task<List<StageResponse>> GetAllAsync(CancellationToken cancellationToken = default);
    Task<StageDetailsResponse?> GetByIdAsync(int id, CancellationToken cancellationToken = default);
}
