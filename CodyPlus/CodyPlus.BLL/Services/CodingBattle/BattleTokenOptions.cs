using Microsoft.IdentityModel.Tokens;

namespace CodyPlus.BLL.Services.CodingBattle;

// A separate credential domain. Never add this key/audience to the application scheme.
public sealed class BattleTokenOptions
{
    public const string Scheme = "CodingBattleBearer";
    public const string Audience = "CodyPlus.CodingBattle";
    public const string TokenType = "cody-battle+jwt";
    public const string Purpose = "coding_battle";
    public const int LifetimeSeconds = 400;
    public const int RegistryCapacity = 64;
    public const int TokensPerMinute = 4;
    public required string Issuer { get; init; }
    public required SymmetricSecurityKey Key { get; init; }
}
