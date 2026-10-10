using CodyPlus.DAL.DTOs.Stages;
using CodyPlus.DAL.Models;
using Mapster;

namespace CodyPlus.BLL.Mapping;

public static class MapsterConfig
{
    public static void RegisterMappings()
    {
        TypeAdapterConfig<Stage, StageResponse>.NewConfig();
        TypeAdapterConfig<Activity, StageActivityResponse>.NewConfig();
        TypeAdapterConfig<Stage, StageDetailsResponse>.NewConfig()
            .Map(destination => destination.Activities,
                source => source.Activities.OrderBy(activity => activity.Order));
    }
}
