using System.Linq.Expressions;
using CodyPlus.DAL.Data;
using Microsoft.EntityFrameworkCore;

namespace CodyPlus.DAL.Repository;

public class GenericRepository<T> : IGenericRepository<T> where T : class
{
    private readonly ApplicationDbContext _context;

    public GenericRepository(ApplicationDbContext context)
    {
        _context = context;
    }

    public Task<List<T>> GetAllAsync(CancellationToken cancellationToken = default) =>
        _context.Set<T>().AsNoTracking().ToListAsync(cancellationToken);

    public Task<T?> GetOneAsync(Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default) =>
        _context.Set<T>().AsNoTracking().FirstOrDefaultAsync(predicate, cancellationToken);

    public async Task<T> CreateAsync(T entity, CancellationToken cancellationToken = default)
    {
        await _context.Set<T>().AddAsync(entity, cancellationToken);
        await _context.SaveChangesAsync(cancellationToken);
        return entity;
    }

    public async Task<bool> UpdateAsync(T entity, CancellationToken cancellationToken = default)
    {
        _context.Set<T>().Update(entity);
        return await _context.SaveChangesAsync(cancellationToken) > 0;
    }

    public async Task<bool> DeleteAsync(T entity, CancellationToken cancellationToken = default)
    {
        _context.Set<T>().Remove(entity);
        return await _context.SaveChangesAsync(cancellationToken) > 0;
    }
}
