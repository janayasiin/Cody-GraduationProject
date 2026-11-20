namespace CodyPlus.DAL.DTOs.Admin;

public sealed class AdminDashboardResponse
{
    public int TotalStudents { get; init; }
    public int NotStartedStudents { get; init; }
    public int StudentsCompletedAtLeastOneStage { get; init; }
    public IReadOnlyList<AdminStageDistributionResponse> StageDistribution { get; init; } = [];
}

public sealed class AdminStageDistributionResponse
{
    public int StageId { get; init; }
    public string StageName { get; init; } = string.Empty;
    public int StudentCount { get; init; }
}
