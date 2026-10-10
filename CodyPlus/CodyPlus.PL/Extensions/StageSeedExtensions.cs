using CodyPlus.DAL.Data;
using CodyPlus.DAL.SeedData;

namespace CodyPlus.PL.Extensions;

public static class StageSeedExtensions
{
    public static async Task SeedStagesAsync(this WebApplication app)
    {
        if (!app.Configuration.GetValue<bool>("StageSeed:Enabled"))
            return;

        await using var scope = app.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await StageSeedData.SeedAsync(context);
        await ActivitySeedData.SeedAsync(context);
    }
}
