using CodyPlus.DAL.DTOs.Stages;
using CodyPlus.DAL.Repository;
using Mapster;

namespace CodyPlus.BLL.Services.Stages;

public class StageService : IStageService
{
    private readonly IStageRepository _stageRepository;

    public StageService(IStageRepository stageRepository)
    {
        _stageRepository = stageRepository;
    }

    public async Task<List<StageResponse>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        var stages = await _stageRepository.GetOrderedAsync(cancellationToken);
        return stages.Adapt<List<StageResponse>>();
    }

    public async Task<StageDetailsResponse?> GetByIdAsync(int id, CancellationToken cancellationToken = default)
    {
        var stage = await _stageRepository.GetDetailsAsync(id, cancellationToken);
        if (stage == null)
        {
            return null;
        }

        return stage.Adapt<StageDetailsResponse>();
    }
}
