using CodyPlus.DAL.Data;
using CodyPlus.DAL.Models;
using Microsoft.EntityFrameworkCore;

namespace CodyPlus.DAL.SeedData;

public static class ActivitySeedData
{
    public static async Task SeedAsync(ApplicationDbContext context)
    {
        var definitions = new (int Order, ActivityType Type, int XpReward)[]
        {
            (1, ActivityType.Lesson, 10),
            (2, ActivityType.Puzzle, 15),
            (3, ActivityType.Game, 20),
            (4, ActivityType.CodingChallenge, 25),
            (5, ActivityType.Quiz, 30)
        };
        var stages = await context.Stages.AsNoTracking()
            .Where(stage => stage.Order >= 1 && stage.Order <= 5)
            .Include(stage => stage.Activities).ToListAsync();
        if (stages.Count != 5)
            throw new InvalidOperationException("Activity seeding requires stages with Orders 1 through 5.");

        // Validate all existing rows before scheduling any inserts. Never repair conflicts silently.
        foreach (var stage in stages)
        {
            if (stage.Activities.Any(activity => !definitions.Any(definition =>
                    definition.Order == activity.Order && definition.Type == activity.Type
                    && definition.XpReward == activity.XpReward))
                || stage.Activities.GroupBy(activity => activity.Type).Any(group => group.Count() > 1))
                throw new InvalidOperationException($"Activity seed conflicts with existing data in stage Order {stage.Order}.");
        }

        var missing = new List<Activity>();
        foreach (var stage in stages)
        {
            foreach (var definition in definitions)
            {
                if (stage.Activities.Any(activity => activity.Order == definition.Order))
                    continue;
                missing.Add(new Activity
                {
                    StageId = stage.Id,
                    Type = definition.Type,
                    Order = definition.Order,
                    XpReward = definition.XpReward
                });
            }
        }
        if (missing.Count == 0)
            return;

        context.Activities.AddRange(missing);
        await context.SaveChangesAsync();
    }
}
