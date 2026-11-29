using CodyPlus.BLL.Services.Authentication;
using CodyPlus.BLL.Services.Email;
using CodyPlus.BLL.Services.Stages;
using CodyPlus.BLL.Services.StudentProgress;
using CodyPlus.BLL.Services.Puzzles;
using CodyPlus.BLL.Services.CodingChallenges;

namespace CodyPlus.PL.Extensions;

public static class ApplicationServicesExtensions
{
    public static IServiceCollection AddApplicationServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<IAuthenticationService, AuthenticationService>();
        services.AddScoped<CodyPlus.BLL.Services.Account.IAccountService, CodyPlus.BLL.Services.Account.AccountService>();
        services.AddScoped<CodyPlus.BLL.Services.Certificates.ICertificateService, CodyPlus.BLL.Services.Certificates.CertificateService>();
        services.AddScoped<CodyPlus.BLL.Services.Admin.IAdminStudentService, CodyPlus.BLL.Services.Admin.AdminStudentService>();
        services.AddScoped<CodyPlus.BLL.Services.Admin.IAdminDashboardService, CodyPlus.BLL.Services.Admin.AdminDashboardService>();
        services.AddScoped<CodyPlus.BLL.Services.Leaderboard.ILeaderboardService, CodyPlus.BLL.Services.Leaderboard.LeaderboardService>();
        services.AddSingleton<ConfirmationEmailResendCooldown>();
        services.AddScoped<ITokenService, TokenService>();
        services.AddScoped<IStageService, StageService>();
        services.AddScoped<StudentProgressService>();
        services.Configure<CodyPlus.BLL.Services.Lessons.LessonVideoOptions>(configuration.GetSection("LessonVideos"));
        services.AddScoped<CodyPlus.BLL.Services.Lessons.LessonVideoProgressService>();
        services.AddScoped<CodyPlus.BLL.Services.Achievements.IAchievementService, CodyPlus.BLL.Services.Achievements.AchievementService>();
        services.AddScoped<IStudentProgressService, CodyPlus.BLL.Services.Achievements.AchievementProgressService>();
        services.AddScoped<IPuzzleService, PuzzleService>();
        services.AddScoped<PuzzleContentImporter>();
        services.AddScoped<ICodingChallengeService, CodingChallengeService>();
        services.AddScoped<CodingChallengeContentImporter>();
        services.AddOptions<EmailConfirmationOptions>()
            .Bind(configuration.GetSection(EmailConfirmationOptions.SectionName))
            .Validate(settings => Uri.TryCreate(settings.PublicBaseUrl, UriKind.Absolute, out var url)
                && url.Scheme == Uri.UriSchemeHttps && !string.IsNullOrWhiteSpace(url.Host)
                && string.IsNullOrEmpty(url.UserInfo) && string.IsNullOrEmpty(url.Query)
                && string.IsNullOrEmpty(url.Fragment),
                "EmailConfirmation:PublicBaseUrl must be an absolute HTTPS URL without credentials, query, or fragment.")
            .ValidateOnStart();
        services.AddOptions<EmailSettings>()
            .Bind(configuration.GetSection(EmailSettings.SectionName))
            .ValidateDataAnnotations()
            .Validate(settings => Uri.CheckHostName(settings.SmtpServer) != UriHostNameType.Unknown,
                "EmailSettings:SmtpServer must be a valid SMTP host name.")
            .ValidateOnStart();
        services.AddScoped<IEmailSender, EmailSender>();
        return services;
    }
}
