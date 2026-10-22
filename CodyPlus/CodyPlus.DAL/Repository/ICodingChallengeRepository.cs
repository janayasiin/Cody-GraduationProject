using CodyPlus.DAL.Models;

namespace CodyPlus.DAL.Repository;

public interface ICodingChallengeRepository : IGenericRepository<CodingChallenge>
{
    Task<CodingChallenge?> GetByActivityIdAsync(int activityId, CancellationToken cancellationToken = default);
    Task ImportAsync(List<CodingChallenge> challenges, CancellationToken cancellationToken = default);
}
