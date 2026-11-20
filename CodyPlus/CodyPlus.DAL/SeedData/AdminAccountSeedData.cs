using CodyPlus.DAL.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;

namespace CodyPlus.DAL.SeedData;

public static class AdminAccountSeedData
{
    public static async Task SeedAsync(UserManager<ApplicationUser> userManager, IConfiguration configuration)
    {
        var email = configuration["IdentitySeed:Admin:Email"];
        var password = configuration["IdentitySeed:Admin:Password"];
        var fullName = configuration["IdentitySeed:Admin:FullName"];

        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password)
            || string.IsNullOrWhiteSpace(fullName))
        {
            throw new InvalidOperationException(
                "Identity seeding requires IdentitySeed:Admin:Email, Password, and FullName in external configuration.");
        }

        var admin = await userManager.FindByEmailAsync(email);
        if (admin is null)
        {
            admin = new ApplicationUser
            {
                UserName = email,
                Email = email,
                FullName = fullName,
                EmailConfirmed = true,
                CreatedAt = DateTimeOffset.UtcNow
            };

            var createResult = await userManager.CreateAsync(admin, password);
            if (!createResult.Succeeded)
            {
                throw new InvalidOperationException(
                    $"Admin creation failed: {string.Join(", ", createResult.Errors.Select(error => error.Code))}");
            }
        }
        else if (await userManager.IsInRoleAsync(admin, IdentityRolesSeedData.AdminRole))
        {
            // Repeated startup must not reset an existing admin's password or profile.
            await EnsureEmailConfirmedAsync(userManager, admin);
            return;
        }
        else if (!await userManager.CheckPasswordAsync(admin, password))
        {
            // An email match alone must never grant an existing account administrator access.
            throw new InvalidOperationException(
                "Admin seeding found an existing non-admin account whose password does not match the configured seed credentials.");
        }

        var roleResult = await userManager.AddToRoleAsync(admin, IdentityRolesSeedData.AdminRole);
        if (!roleResult.Succeeded)
        {
            throw new InvalidOperationException(
                $"Admin role assignment failed: {string.Join(", ", roleResult.Errors.Select(error => error.Code))}");
        }
        await EnsureEmailConfirmedAsync(userManager, admin);
    }

    private static async Task EnsureEmailConfirmedAsync(UserManager<ApplicationUser> userManager, ApplicationUser admin)
    {
        if (admin.EmailConfirmed) return;

        // Only the trusted, configured seeded Admin is confirmed here, never public registrations.
        admin.EmailConfirmed = true;
        var result = await userManager.UpdateAsync(admin);
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(
                $"Seeded Admin email confirmation failed: {string.Join(", ", result.Errors.Select(error => error.Code))}");
        }
    }
}
