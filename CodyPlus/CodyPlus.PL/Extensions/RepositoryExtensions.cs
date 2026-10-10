using CodyPlus.DAL.Repository;

namespace CodyPlus.PL.Extensions;

public static class RepositoryExtensions
{
    public static IServiceCollection AddRepositories(this IServiceCollection services)
    {
        services.AddScoped(typeof(IGenericRepository<>), typeof(GenericRepository<>));
        services.AddScoped<IStageRepository, StageRepository>();
        return services;
    }
}
