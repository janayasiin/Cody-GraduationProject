using CodyPlus.PL.Extensions;

namespace CodyPlus.PL
{
    public class Program
    {
        public static async Task Main(string[] args)
        {
            var builder = WebApplication.CreateBuilder(args);

            // Add services to the container.
            builder.Services.AddPersistentDataProtection(builder.Environment);
            builder.Services.AddDatabaseServices(builder.Configuration);
            builder.Services.AddIdentityServices();
            builder.Services.AddApplicationServices(builder.Configuration);
            builder.Services.AddPasswordResetRateLimiting();
            builder.Services.AddJwtAuthentication(builder.Configuration);
            builder.Services.AddFrontendCors();
            builder.Services.AddSpaAntiforgery();

            builder.Services.AddControllers().AddAuthenticationResponseCodes();
            builder.Services.AddSwaggerDocumentation();

            var app = builder.Build();
            await app.SeedIdentityAsync();

            // Configure the HTTP request pipeline.
            // Temporarily available in Production for API integration testing.
            app.MapOpenApi();
            app.UseSwaggerUI(options =>
                options.SwaggerEndpoint("/openapi/v1.json", "CodyPlus API v1"));

            app.UseHttpsRedirection();

            app.UseRouting();
            app.UseCors(CorsExtensions.FrontendPolicy);
            app.UseRateLimiter();

            app.UseAuthentication();
            app.UseAuthorization();


            app.MapControllers();

            await app.RunAsync();
        }
    }
}
