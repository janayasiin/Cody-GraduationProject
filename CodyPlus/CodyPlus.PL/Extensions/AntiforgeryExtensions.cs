using CodyPlus.PL.Filters;

namespace CodyPlus.PL.Extensions;

public static class AntiforgeryExtensions
{
    public static IServiceCollection AddSpaAntiforgery(this IServiceCollection services)
    {
        services.AddScoped<CsrfValidationFilter>();
        services.AddAntiforgery(options =>
        {
            options.HeaderName = "X-CSRF-TOKEN";
            options.Cookie.Name = "__Host-codyplus_csrf";
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.None;
            options.Cookie.Path = "/";
            options.Cookie.IsEssential = true;
        });
        return services;
    }
}
