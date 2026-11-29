using CodyPlus.DAL.Repository;

namespace CodyPlus.PL.Extensions;

public static class RepositoryExtensions
{
    public static IServiceCollection AddRepositories(this IServiceCollection services)
    {
        services.AddScoped(typeof(IGenericRepository<>), typeof(GenericRepository<>));
        services.AddScoped<ILeaderboardRepository, LeaderboardRepository>();
        services.AddScoped<IUserAchievementRepository, UserAchievementRepository>();
        services.AddScoped<IUserLoginDayRepository, UserLoginDayRepository>();
        services.AddScoped<IStageRepository, StageRepository>();
        services.AddScoped<IUserActivityProgressRepository, UserActivityProgressRepository>();
        services.AddScoped<ILessonVideoProgressRepository, LessonVideoProgressRepository>();
        services.AddScoped<IPuzzleRepository, PuzzleRepository>();
        services.AddScoped<ICodingChallengeRepository, CodingChallengeRepository>();
        services.AddScoped<ICodingChallengeHintRepository, CodingChallengeHintRepository>();
        return services;
    }
}
