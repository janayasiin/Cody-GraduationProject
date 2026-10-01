using Microsoft.AspNetCore.Identity;

namespace CodyPlus.DAL.SeedData;

public static class IdentityRolesSeedData
{
    public const string UserRole = "User";
    public const string AdminRole = "Admin";

    public static async Task SeedAsync(RoleManager<IdentityRole> roleManager)
    {
        foreach (var roleName in new[] { UserRole, AdminRole })
        {
            if (await roleManager.RoleExistsAsync(roleName))
            {
                continue;
            }

            var result = await roleManager.CreateAsync(new IdentityRole(roleName));
            if (!result.Succeeded)
            {
                throw new InvalidOperationException(
                    $"Identity role seeding failed: {string.Join(", ", result.Errors.Select(error => error.Code))}");
            }
        }
    }
}
