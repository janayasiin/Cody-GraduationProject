using CodyPlus.DAL.DTOs.Stages;
using CodyPlus.DAL.DTOs.StudentProgress;
using CodyPlus.DAL.Models;
using Mapster;

namespace CodyPlus.BLL.Mapping;

public static class MapsterConfig
{
    public static void RegisterMappings()
    {
        TypeAdapterConfig<Stage, StageResponse>.NewConfig();
        TypeAdapterConfig<Activity, StageActivityResponse>.NewConfig();
        TypeAdapterConfig<Activity, ActivityProgressResponse>.NewConfig()
            .Map(destination => destination.ActivityId, source => source.Id)
            .Ignore(destination => destination.IsCompleted)
            .Ignore(destination => destination.IsUnlocked);
        TypeAdapterConfig<Stage, StageDetailsResponse>.NewConfig()
            .Map(destination => destination.Activities,
                source => source.Activities.OrderBy(activity => activity.Order));
    }
}
