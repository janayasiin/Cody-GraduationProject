namespace CodyPlus.DAL.DTOs.Authentication;

public class LoginResponse
{
    public string AccessToken { get; set; } = string.Empty;
    public DateTimeOffset ExpiresAt { get; set; }
    public AuthenticationUserResponse User { get; set; } = new();
}
