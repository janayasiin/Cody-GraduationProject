using CodyPlus.DAL.DTOs.Authentication;
using CodyPlus.DAL.Models;

namespace CodyPlus.BLL.Services.Authentication;

public interface ITokenService
{
    LoginResponse CreateAccessToken(ApplicationUser user, IList<string> roles);
    string GenerateRefreshToken();
    string HashRefreshToken(string rawToken);
}
