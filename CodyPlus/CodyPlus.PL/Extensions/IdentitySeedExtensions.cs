using CodyPlus.DAL.Models;
using CodyPlus.PL.SeedData;
using Microsoft.AspNetCore.Identity;

namespace CodyPlus.PL.Extensions;

public static class IdentitySeedExtensions
{
    public static async Task SeedIdentityAsync(this WebApplication app)
    {
        // Enable only after the Identity schema has been created in a later step.
        if (!app.Configuration.GetValue<bool>("IdentitySeed:Enabled"))
        {
            return;
        }

        await using var scope = app.Services.CreateAsyncScope();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

        await IdentityRolesSeedData.SeedAsync(roleManager);
        await AdminAccountSeedData.SeedAsync(userManager, app.Configuration);
    }
}
