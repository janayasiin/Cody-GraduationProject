namespace CodyPlus.BLL.Services.Authentication;

public sealed class LoginResult
{
    public AuthenticationSession? Session { get; init; }
    public string? Error { get; init; }
    public string? Code { get; init; }
}
