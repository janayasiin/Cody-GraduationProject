using CodyPlus.BLL.Services.CodingBattle;
using CodyPlus.PL.Hubs;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;

namespace CodyPlus.PL.Extensions;

public static class CodingBattleExtensions
{
    public static IServiceCollection AddCodingBattle(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection("CodingBattle").Get<BattleOptions>() ?? new();
        options.Validate();
        services.AddSingleton(options);
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.TryAddSingleton(new BattleAuthenticationClock(TimeProvider.System));
        services.AddSingleton<BattleSecurityDiagnostics>();
        services.AddSingleton<BattleAuthenticationGuard>();
        services.PostConfigure<LoggerFilterOptions>(logging =>
        {
            // Wrap, rather than replace, existing provider/category thresholds and predicates.
            // A catch-all fallback preserves MinLevel when no configured rule matches.
            static bool Allowed(string? category) => !BattleAuthenticationLogScope.Active
                || category?.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal) != true;
            var rules = logging.Rules.ToArray(); logging.Rules.Clear();
            logging.Rules.Add(new(null, null, logging.MinLevel, (_, category, _) => Allowed(category)));
            foreach (var rule in rules)
            {
                var original = rule.Filter;
                logging.Rules.Add(new(rule.ProviderName, rule.CategoryName, rule.LogLevel,
                    (provider, category, level) => Allowed(category) && (original?.Invoke(provider, category, level) ?? true)));
            }
        });
        // Only this new endpoint uses the bounded account proof. All existing REST callbacks
        // and authentication behavior remain unchanged.
        services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, jwt =>
        {
            var validated = jwt.Events.OnTokenValidated;
            jwt.Events.OnTokenValidated = context =>
            {
                if (!BattleRequestProof.IsIssuance(context.HttpContext)) return validated(context);
                if (BattleRequestProof.Get(context.HttpContext, context.Principal) is null)
                    context.Fail("The Battle issuance account is unavailable.");
                return Task.CompletedTask;
            };
        });
        if (!options.Enabled) return services;
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.AddBattleJwt(configuration);
        if (!services.Any(d => d.ServiceType == typeof(IBattleQuestionPreparer))) services.AddCodingBattleQuestions(configuration);
        services.AddScoped<BattleAccessService>();
        services.AddSingleton<IBattleAccessChecks, ScopedBattleAccessChecks>();
        services.AddSignalR().AddHubOptions<CodingBattleHub>(hub =>
        {
            hub.EnableDetailedErrors = false;
            hub.MaximumReceiveMessageSize = options.MaximumReceiveMessageBytes;
            hub.MaximumParallelInvocationsPerClient = options.MaximumParallelInvocationsPerClient;
            hub.HandshakeTimeout = TimeSpan.FromSeconds(options.InitializationTimeoutSeconds);
            hub.ClientTimeoutInterval = TimeSpan.FromSeconds(options.ClientTimeoutSeconds);
            hub.KeepAliveInterval = TimeSpan.FromSeconds(options.KeepAliveSeconds);
        }).AddJsonProtocol(json =>
        {
            json.PayloadSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            json.PayloadSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.Never;
        });
        services.AddSingleton<BattleEventDispatcher>();
        services.AddSingleton<IBattleEventSink>(provider => provider.GetRequiredService<BattleEventDispatcher>());
        services.AddSingleton(provider => new BattleCoordinator(options, provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<IBattleAccessChecks>(), new ScopedBattleQuestionPreparer(provider.GetRequiredService<IServiceScopeFactory>()),
            provider.GetRequiredService<IBattleEventSink>(), provider.GetService<IBattleAvailability>()));
        services.AddHostedService<BattleLifetime>();
        // Hosting request-start/finish logs include query strings before middleware can redact them.
        // Enabled Battle must not emit browser query JWTs through those framework loggers.
        services.AddLogging(logging =>
        {
            logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.None);
            logging.AddFilter("Microsoft.AspNetCore.HttpLogging", LogLevel.None);
            logging.AddFilter("Microsoft.AspNetCore.Authentication.JwtBearer", LogLevel.None);
        });
        return services;
    }

    public static IApplicationBuilder UseCodingBattleSecurity(this IApplicationBuilder app)
    {
        return app.Use(async (context, next) =>
        {
            var issuance = BattleRequestProof.IsIssuance(context);
            if (!issuance && !app.ApplicationServices.GetRequiredService<BattleOptions>().Enabled) { await next(context); return; }
            if ((issuance || BattleIdentity.IsPath(context.Request.Path)) && context.Request.Headers.TryGetValue("Origin", out var origins))
            {
                var provider = context.RequestServices.GetRequiredService<ICorsPolicyProvider>();
                var policy = await provider.GetPolicyAsync(context, CorsExtensions.FrontendPolicy);
                if (origins.Count != 1 || policy is null || policy.AllowAnyOrigin
                    || (!policy.Origins.Contains(origins[0]!, StringComparer.Ordinal)
                        && !string.Equals(origins[0], "https://codyplus.runasp.net", StringComparison.Ordinal)))
                { context.Response.StatusCode = StatusCodes.Status403Forbidden; return; }
            }
            if (issuance) { await BattleTransportSecurity.Issue(context, next); return; }
            if (BattleIdentity.IsPath(context.Request.Path)) await BattleTransportSecurity.Invoke(context, next);
            else await next(context);
        });
    }
    public static WebApplication MapCodingBattle(this WebApplication app)
    {
        if (app.Services.GetRequiredService<BattleOptions>().Enabled)
            app.MapHub<CodingBattleHub>(CodingBattleHub.Route, options =>
            {
                options.CloseOnAuthenticationExpiration = true;
                options.AllowStatefulReconnects = false;
                options.Transports = HttpTransportType.LongPolling;
            }).RequireCors(CorsExtensions.FrontendPolicy);
        return app;
    }
}

// Lifecycle only: no polling/background generation and no scoped service retained.
internal sealed class BattleLifetime(IServiceProvider services, IHostApplicationLifetime application, TimeProvider clock,
    BattleOptions options, ILogger<BattleLifetime> logger) : IHostedService, IDisposable
{
    private readonly object gate = new();
    private Task? stopping;
    private CancellationTokenRegistration registration;
    private bool started;
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!services.GetRequiredService<IServiceProviderIsService>().IsService(typeof(IBattleQuestionPreparer)))
            throw new InvalidOperationException("Coding Battle cannot start without a production question preparer. Keep CodingBattle disabled.");
        _ = services.GetRequiredService<BattleCoordinator>();
        started = true;
        registration = application.ApplicationStopping.Register(() =>
        {
            var task = Stop();
            _ = task.ContinueWith(completed =>
            {
                if (completed.Exception is not null) logger.LogError("Coding Battle shutdown failed.");
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        });
        return Task.CompletedTask;
    }
    private Task Stop() { lock (gate) return stopping ??= StopCoreAsync(); }
    private async Task StopCoreAsync()
    {
        if (!started) return;
        var start = clock.GetTimestamp();
        await services.GetRequiredService<BattleCoordinator>().DisposeAsync();
        var remaining = TimeSpan.FromSeconds(options.ShutdownTimeoutSeconds) - clock.GetElapsedTime(start, clock.GetTimestamp());
        await services.GetRequiredService<BattleEventDispatcher>().StopAsync(remaining);
    }
    public Task StopAsync(CancellationToken cancellationToken) => Stop().WaitAsync(cancellationToken);
    public void Dispose() => registration.Dispose();
}
