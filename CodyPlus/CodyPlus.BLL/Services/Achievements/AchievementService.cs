using CodyPlus.BLL.Services.StudentProgress;
using CodyPlus.DAL.DTOs.Achievements;
using CodyPlus.DAL.Models;
using CodyPlus.DAL.Repository;

namespace CodyPlus.BLL.Services.Achievements;

public class AchievementService : IAchievementService
{
    private readonly StudentProgressService _progressService;
    private readonly IUserActivityProgressRepository _progressRepository;
    private readonly IUserAchievementRepository _achievementRepository;
    private readonly IUserLoginDayRepository _loginRepository;

    public AchievementService(StudentProgressService progressService, IUserActivityProgressRepository progressRepository,
        IUserAchievementRepository achievementRepository, IUserLoginDayRepository loginRepository)
    {
        _progressService = progressService;
        _progressRepository = progressRepository;
        _achievementRepository = achievementRepository;
        _loginRepository = loginRepository;
    }

    public async Task<AchievementsResponse> GetAsync(string userId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        var earned = (await _achievementRepository.GetForUserAsync(userId, cancellationToken)).ToDictionary(row => row.Code);
        return new AchievementsResponse
        {
            EarnedCount = earned.Count,
            Achievements = Enum.GetValues<AchievementCode>().Select(code => new AchievementResponse
            {
                Code = code.ToString(), IsEarned = earned.ContainsKey(code),
                EarnedAt = earned.TryGetValue(code, out var award) ? award.EarnedAt : null
            }).ToList()
        };
    }

    public async Task AwardEligibleAsync(string userId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        // Read the existing calculation directly, never through the completion decorator.
        var progress = await _progressService.GetProgressAsync(userId, cancellationToken);
        var firstStage = progress.Stages.SingleOrDefault(stage => stage.Order == 1);
        var eligible = new List<AchievementCode>();
        if (firstStage != null)
        {
            if (firstStage.Activities.Any(activity => activity.Type == ActivityType.Game && activity.IsCompleted))
            {
                eligible.Add(AchievementCode.FirstGame);
            }
            if (firstStage.Activities.Any(activity => activity.Type == ActivityType.CodingChallenge && activity.IsCompleted))
            {
                eligible.Add(AchievementCode.FirstCodingChallenge);
            }
            if (firstStage.Activities.Count == 5 && firstStage.Activities.All(activity => activity.IsCompleted))
            {
                eligible.Add(AchievementCode.StageOneComplete);
            }
        }
        if (progress.TotalXp >= 250)
        {
            eligible.Add(AchievementCode.Halfway);
        }
        if (progress.TotalXp >= 500 && progress.Stages.Count == 5
            && progress.Stages.All(stage => stage.Activities.Count == 5 && stage.Activities.All(activity => activity.IsCompleted)))
        {
            eligible.Add(AchievementCode.CodyPlusLegend);
        }
        var catalogIds = progress.Stages.SelectMany(stage => stage.Activities).Select(activity => activity.ActivityId).ToHashSet();
        var completions = await _progressRepository.GetCompletedActivitiesAsync(userId, cancellationToken);
        var completionDays = completions.Where(row => catalogIds.Contains(row.ActivityId))
            .Select(row => DateOnly.FromDateTime(row.CompletedAt.UtcDateTime)).ToHashSet();
        var qualifyingDays = (await _loginRepository.GetDatesAsync(userId, cancellationToken))
            .Where(completionDays.Contains).Distinct().OrderBy(date => date).ToList();
        for (var index = 2; index < qualifyingDays.Count; index++)
        {
            if (qualifyingDays[index].DayNumber - qualifyingDays[index - 1].DayNumber == 1
                && qualifyingDays[index - 1].DayNumber - qualifyingDays[index - 2].DayNumber == 1)
            {
                eligible.Add(AchievementCode.ThreeQualifyingDays);
                break;
            }
        }
        var now = DateTimeOffset.UtcNow;
        foreach (var code in eligible)
        {
            await _achievementRepository.AddIfMissingAsync(userId, code, now, cancellationToken);
        }
    }
}
