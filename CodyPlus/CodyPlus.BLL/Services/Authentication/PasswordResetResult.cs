namespace CodyPlus.BLL.Services.Authentication;

public record PasswordResetResult(bool Succeeded, string[] Errors)
{
    public string[] ErrorCodes { get; init; } = [];
}
