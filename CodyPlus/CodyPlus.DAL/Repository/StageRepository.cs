using CodyPlus.DAL.Data;
using CodyPlus.DAL.Models;
using Microsoft.EntityFrameworkCore;

namespace CodyPlus.DAL.Repository;

public class StageRepository : GenericRepository<Stage>, IStageRepository
{
    private readonly ApplicationDbContext _context;

    public StageRepository(ApplicationDbContext context) : base(context)
    {
        _context = context;
    }

    public Task<List<Stage>> GetOrderedAsync(CancellationToken cancellationToken = default) =>
        _context.Stages.AsNoTracking()
            .OrderBy(stage => stage.Order)
            .ToListAsync(cancellationToken);

    public async Task<List<Stage>> GetWithActivitiesAsync(CancellationToken cancellationToken = default)
    {
        var stages = await _context.Stages.AsNoTracking()
            .Include(stage => stage.Activities.OrderBy(activity => activity.Order))
            .OrderBy(stage => stage.Order)
            .ToListAsync(cancellationToken);

        foreach (var stage in stages)
        {
            stage.Activities = stage.Activities.OrderBy(activity => activity.Order).ToList();
        }

        return stages;
    }

    public async Task<Stage?> GetDetailsAsync(int id, CancellationToken cancellationToken = default)
    {
        var stage = await _context.Stages.AsNoTracking()
            .Include(stage => stage.Activities.OrderBy(activity => activity.Order))
            .SingleOrDefaultAsync(stage => stage.Id == id, cancellationToken);

        // Explicitly order the collection rather than relying on EF insertion order.
        if (stage is not null)
            stage.Activities = stage.Activities.OrderBy(activity => activity.Order).ToList();

        return stage;
    }
}
