namespace CodyPlus.DAL.DTOs.Authentication;

public class VerifyPasswordResetCodeResponse
{
    public string ResetToken { get; init; } = string.Empty;
    public DateTimeOffset ExpiresAt { get; init; }
}
