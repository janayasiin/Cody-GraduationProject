using CodyPlus.DAL.Models;

namespace CodyPlus.DAL.Repository;

public interface IUserLoginDayRepository : IGenericRepository<UserLoginDay>
{
    Task RecordAsync(string userId, DateTimeOffset successfulLoginAt, CancellationToken cancellationToken = default);
    Task<List<DateOnly>> GetDatesAsync(string userId, CancellationToken cancellationToken = default);
}
