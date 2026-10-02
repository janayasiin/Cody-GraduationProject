using CodyPlus.DAL.DTOs.Authentication;

namespace CodyPlus.BLL.Services.Authentication;

// Internal service outcome; the API returns only the response DTO or validation errors.
public record RegisterResult(RegisterResponse? User, string[] Errors)
{
    public string[] ErrorCodes { get; init; } = [];
}
