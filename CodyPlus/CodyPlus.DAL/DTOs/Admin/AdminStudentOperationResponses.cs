namespace CodyPlus.DAL.DTOs.Admin;

// Documentation schemas for the existing controller response shapes.
public sealed class AdminCreateStudentResponse
{
    public string StudentId { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
}

public sealed class AdminUpdateStudentResponse
{
    public string Status { get; init; } = string.Empty;
    public bool EmailPending { get; init; }
}

public sealed class AdminStudentStatusResponse
{
    public string Status { get; init; } = string.Empty;
}
