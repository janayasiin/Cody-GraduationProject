using CodyPlus.BLL.Services.CodingChallenges;
using CodyPlus.BLL.Services.CodingChallenges.Advisory;

namespace CodyPlus.PL.Extensions;

public static class CodingChallengeExtensions
{
    public static IServiceCollection AddCodingChallengeIntegrations(this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddOptions<CodingChallengeAdvisoryOptions>()
            .Bind(configuration.GetSection(CodingChallengeAdvisoryOptions.SectionName));
        services.AddSingleton<ICodingChallengeAdvisoryValidator, Stage2CodingChallengeAdvisoryValidator>();

        services.AddOptions<Judge0Options>()
            .Bind(configuration.GetSection(Judge0Options.SectionName))
            .Validate(options => Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out var uri)
                && uri.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(uri.UserInfo)
                && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment)
                && options.LanguageId > 0 && options.RequestTimeoutSeconds is >= 1 and <= 60
                && options.PollIntervalMilliseconds is >= 100 and <= 2000
                && options.MaxPollAttempts is >= 1 and <= 40
                && options.CpuTimeLimitSeconds is > 0 and <= 10
                && options.CpuExtraTimeSeconds is >= 0 and <= 5
                && options.MemoryLimitKb is >= 32768 and <= 524288
                && options.MaxSourceCodeCharacters is >= 100 and <= 20000
                && options.MaxInputCharacters is >= 0 and <= 4000
                && options.MaxOutputCharacters is >= 100 and <= 8000
                && options.MaxCompileOutputCharacters is >= 100 and <= 4000
                && options.MaxTestCases is >= 1 and <= 20,
                "CodingChallenges:Judge0 configuration is invalid.")
            .ValidateOnStart();

        services.AddOptions<GeminiOptions>()
            .Bind(configuration.GetSection(GeminiOptions.SectionName))
            .Validate(options => Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out var uri)
                && uri.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(uri.UserInfo)
                && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment)
                && !string.IsNullOrWhiteSpace(options.Model) && options.Model.Length <= 100
                && options.RequestTimeoutSeconds is >= 1 and <= 60
                && options.MaxOutputTokens is >= 32 and <= 512
                && options.MaxHintCharacters is >= 100 and <= 1200,
                "CodingChallenges:Gemini configuration is invalid.")
            .ValidateOnStart();

        services.AddHttpClient<IJudge0Client, Judge0Client>((provider, client) =>
        {
            var options = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<Judge0Options>>().Value;
            client.BaseAddress = new Uri(options.BaseUrl.EndsWith('/') ? options.BaseUrl : options.BaseUrl + "/");
            client.Timeout = Timeout.InfiniteTimeSpan;
        }).RemoveAllLoggers();
        services.AddHttpClient<IGeminiHintClient, GeminiHintClient>((provider, client) =>
        {
            var options = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<GeminiOptions>>().Value;
            client.BaseAddress = new Uri(options.BaseUrl.EndsWith('/') ? options.BaseUrl : options.BaseUrl + "/");
            client.Timeout = Timeout.InfiniteTimeSpan;
        });
        return services;
    }
}
