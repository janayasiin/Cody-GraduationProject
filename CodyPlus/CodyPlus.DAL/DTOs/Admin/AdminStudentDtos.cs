using System.ComponentModel.DataAnnotations;

namespace CodyPlus.DAL.DTOs.Admin;

public sealed class AdminStudentListResponse
{
    public IReadOnlyList<AdminStudentResponse> Students { get; init; } = [];
    public int Page { get; init; }
    public int PageSize { get; init; }
    public int TotalCount { get; init; }
}

public class AdminStudentResponse
{
    public string Id { get; init; } = string.Empty;
    public string FullName { get; init; } = string.Empty;
    public string Email { get; init; } = string.Empty;
    public int? CurrentStage { get; init; }
    public int TotalXp { get; init; }
    public int CompletedActivitiesCount { get; init; }
    public DateTimeOffset? CreatedAt { get; init; }
    public string AccountStatus { get; init; } = "Active";
}

public sealed class AdminStudentDetailsResponse : AdminStudentResponse
{
    public int CompletedStagesCount { get; init; }
    public IReadOnlyList<AdminStudentStageResponse> Stages { get; init; } = [];
}

public sealed class AdminStudentStageResponse
{
    public int StageId { get; init; }
    public int Order { get; init; }
    public int CompletedActivitiesCount { get; init; }
    public int ProgressPercentage { get; init; }
    public bool IsUnlocked { get; init; }
}

public sealed class AdminCreateStudentRequest
{
    [Required, StringLength(100, MinimumLength = 1)] public string FullName { get; init; } = string.Empty;
    [Required, EmailAddress, StringLength(256)] public string Email { get; init; } = string.Empty;
    [Required] public string TemporaryPassword { get; init; } = string.Empty;
}

public sealed class AdminUpdateStudentRequest
{
    [Required, StringLength(100, MinimumLength = 1)] public string FullName { get; init; } = string.Empty;
    [Required, EmailAddress, StringLength(256)] public string Email { get; init; } = string.Empty;
}

public sealed class AdminStudentPageRequest
{
    [Range(1, 1_000_000)] public int Page { get; init; } = 1;
    [Range(1, 100)] public int PageSize { get; init; } = 25;
    [StringLength(200)] public string? Search { get; init; }
    public bool IncludeDeactivated { get; init; }
}

public sealed class AdminEmailConfirmationRequest
{
    [Required] public string UserId { get; init; } = string.Empty;
    [Required] public string Token { get; init; } = string.Empty;
}
