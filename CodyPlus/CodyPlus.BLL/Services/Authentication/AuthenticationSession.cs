using CodyPlus.DAL.DTOs.Authentication;
using System.Text.Json.Serialization;

namespace CodyPlus.BLL.Services.Authentication;

// Internal service outcome. Controllers serialize only the safe DTO, never this object.
public sealed class AuthenticationSession
{
    public required LoginResponse Response { get; init; }
    [JsonIgnore]
    public required string RawRefreshToken { get; init; }
    [JsonIgnore]
    public DateTimeOffset RefreshTokenExpiresAt { get; init; }
}
