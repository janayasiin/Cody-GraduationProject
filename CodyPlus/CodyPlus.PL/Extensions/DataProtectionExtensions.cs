using Microsoft.AspNetCore.DataProtection;

namespace CodyPlus.PL.Extensions;

public static class DataProtectionExtensions
{
    public static IServiceCollection AddPersistentDataProtection(
        this IServiceCollection services, IWebHostEnvironment environment)
    {
        var keyPath = Path.Combine(environment.ContentRootPath, "..", "Private", "dataprotection-keys");
        var keyDirectory = Directory.CreateDirectory(keyPath);

        services.AddDataProtection()
            .SetApplicationName("CodyPlus")
            .PersistKeysToFileSystem(keyDirectory);

        return services;
    }
}
