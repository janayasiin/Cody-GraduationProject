using CodyPlus.PL.Extensions;
using CodyPlus.BLL.Mapping;
using CodyPlus.PL.ExceptionHandling;
using CodyPlus.PL.Commands;

namespace CodyPlus.PL
{
    public class Program
    {
        public static async Task Main(string[] args)
        {
            var builder = WebApplication.CreateBuilder(args);
            if (await PuzzleImportCommand.TryRunAsync(builder, args))
            {
                return;
            }
            if (await CodingChallengeImportCommand.TryRunAsync(builder, args))
            {
                return;
            }
            MapsterConfig.RegisterMappings();

            // Add services to the container.
            builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
            builder.Services.AddProblemDetails();
            builder.Services.AddPersistentDataProtection(builder.Environment);
            builder.Services.AddDatabaseServices(builder.Configuration);
            builder.Services.AddIdentityServices();
            builder.Services.AddRepositories();
            builder.Services.AddApplicationServices(builder.Configuration);
            builder.Services.AddCodingChallengeIntegrations(builder.Configuration);
            builder.Services.AddAuthenticationRateLimiting(builder.Configuration);
            builder.Services.AddPasswordResetRateLimiting();
            builder.Services.AddEmailConfirmationRateLimiting();
            builder.Services.AddPuzzleRateLimiting();
            builder.Services.AddCodingChallengeRateLimiting(builder.Configuration);
            builder.Services.AddJwtAuthentication(builder.Configuration);
            builder.Services.AddFrontendCors();
            builder.Services.AddCodingBattle(builder.Configuration);
            builder.Services.AddSpaAntiforgery();

            builder.Services.AddControllers().AddAuthenticationResponseCodes();
            builder.Services.AddSwaggerDocumentation();

            var app = builder.Build();
            await app.SeedIdentityAsync();
            await app.SeedStagesAsync();

            // Configure the HTTP request pipeline.
            app.UseExceptionHandler(new ExceptionHandlerOptions
            {
                // Keep Development diagnostic events; the handler logs in every environment.
                SuppressDiagnosticsCallback = _ => !app.Environment.IsDevelopment()
            });

            // Temporarily available in Production for API integration testing.
            app.MapOpenApi();
            app.UseSwaggerUI(options =>
                options.SwaggerEndpoint("/openapi/v1.json", "CodyPlus API v1"));

            app.UseHttpsRedirection();

            app.UseRouting();
            app.UseCors(CorsExtensions.FrontendPolicy);
            app.UseCodingBattleSecurity();
            app.UseRateLimiter();

            app.UseAuthentication();
            app.UseAuthorization();


            app.MapControllers();
            app.MapCodingBattle();

            await app.RunAsync();
        }
    }
}
