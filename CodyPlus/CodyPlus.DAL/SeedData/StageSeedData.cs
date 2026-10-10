using CodyPlus.DAL.Data;
using CodyPlus.DAL.Models;
using Microsoft.EntityFrameworkCore;

namespace CodyPlus.DAL.SeedData;

public static class StageSeedData
{
    public static async Task SeedAsync(ApplicationDbContext context)
    {
        var stages = new Stage[]
        {
            new() { Order = 1 },
            new() { Order = 2 },
            new() { Order = 3 },
            new() { Order = 4 },
            new() { Order = 5 }
        };

        var existingOrders = await context.Stages.Select(stage => stage.Order).ToListAsync();
        // Order is the stable seed key. Never overwrite existing records.
        var missingStages = stages.Where(stage => !existingOrders.Contains(stage.Order)).ToArray();
        if (missingStages.Length == 0)
            return;

        context.Stages.AddRange(missingStages);
        await context.SaveChangesAsync();
    }
}
