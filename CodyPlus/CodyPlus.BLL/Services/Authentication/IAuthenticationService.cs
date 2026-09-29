using CodyPlus.DAL.DTOs.Authentication;

namespace CodyPlus.BLL.Services.Authentication;

public interface IAuthenticationService
{
    Task<RegisterResult> RegisterAsync(RegisterRequest request);
    Task<AuthenticationSession?> LoginAsync(LoginRequest request);
    Task<AuthenticationSession?> RefreshAsync(string rawRefreshToken);
    Task LogoutAsync(string? rawRefreshToken);
}
