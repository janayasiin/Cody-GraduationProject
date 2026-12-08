using CodyPlus.BLL.Services.CodingBattle;
using CodyPlus.BLL.Services.CodingChallenges;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CodyPlus.PL.Extensions;

public static class CodingBattleQuestionExtensions
{
    public const string GeminiClientName = "CodingBattle.Gemini";
    public static IServiceCollection AddCodingBattleQuestions(this IServiceCollection services, IConfiguration configuration)
    {
        BattleQuestionOptions options;
        try { options = configuration.GetSection("CodingBattle").Get<BattleQuestionOptions>() ?? new(); }
        catch (InvalidOperationException) { options = new() { MinimumFallbackQuestions = 0 }; }
        services.AddSingleton(options);
        services.AddOptions<GeminiOptions>().Bind(configuration.GetSection(GeminiOptions.SectionName));
        services.AddOptions<Judge0Options>().Bind(configuration.GetSection(Judge0Options.SectionName));
        services.TryAddSingleton<IBattleRandom,BattleCryptoRandom>();
        services.AddSingleton<BattleTemplateCatalog>();
        services.AddSingleton<BattleFallbackBank>();
        services.AddSingleton<BattleProviderLimits>();
        services.AddSingleton<IBattleAvailability,BattleQuestionAvailability>();
        services.AddHttpClient(GeminiClientName,client=>client.Timeout=Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(()=>new HttpClientHandler{AllowAutoRedirect=false})
            .RedactLoggedHeaders(_=>true);
        services.TryAddTransient<IBattleGeminiClient>(provider=>new GeminiBattleQuestionClient(
            provider.GetRequiredService<IHttpClientFactory>().CreateClient(GeminiClientName),
            provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<GeminiOptions>>(),options,
            provider.GetRequiredService<BattleTemplateCatalog>(),provider.GetRequiredService<BattleProviderLimits>(),
            provider.GetRequiredService<TimeProvider>(),provider.GetRequiredService<ILogger<GeminiBattleQuestionClient>>()));
        if(!services.Any(d=>d.ServiceType==typeof(IJudge0Client)))
            services.AddHttpClient<IJudge0Client,Judge0Client>((provider,client)=>
            {
                var judge=provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<Judge0Options>>().Value;
                client.BaseAddress=new Uri(judge.BaseUrl.TrimEnd('/')+"/");client.Timeout=Timeout.InfiniteTimeSpan;
            }).RemoveAllLoggers();
        services.AddScoped<BattleQuestionValidator>();
        services.TryAddScoped<IBattleQuestionPreparer,BattleQuestionService>();
        return services;
    }
}
