using CodyPlus.DAL.Models;

namespace CodyPlus.DAL.Repository;

public interface IStageRepository : IGenericRepository<Stage>
{
    Task<List<Stage>> GetOrderedAsync(CancellationToken cancellationToken = default);
    Task<List<Stage>> GetWithActivitiesAsync(CancellationToken cancellationToken = default);
    Task<Stage?> GetDetailsAsync(int id, CancellationToken cancellationToken = default);
}
