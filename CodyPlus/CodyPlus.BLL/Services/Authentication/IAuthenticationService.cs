using CodyPlus.DAL.DTOs.Authentication;

namespace CodyPlus.BLL.Services.Authentication;

public interface IAuthenticationService
{
    Task<RegisterResult> RegisterAsync(RegisterRequest request);
    Task<LoginResult> LoginAsync(LoginRequest request);
    Task<bool> ConfirmEmailAsync(string? userId, string? token);
    Task ResendConfirmationEmailAsync(string email);
    Task<AuthenticationSession?> RefreshAsync(string rawRefreshToken);
    Task LogoutAsync(string? rawRefreshToken);
    Task SendPasswordResetCodeAsync(string email);
    Task<VerifyPasswordResetCodeResponse?> VerifyPasswordResetCodeAsync(VerifyPasswordResetCodeRequest request);
    Task<PasswordResetResult> ResetPasswordAsync(ResetPasswordRequest request);
}
