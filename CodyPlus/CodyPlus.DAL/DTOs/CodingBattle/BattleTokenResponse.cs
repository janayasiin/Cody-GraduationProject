namespace CodyPlus.DAL.DTOs.CodingBattle;

public sealed record BattleTokenResponse(string BattleToken, DateTimeOffset ExpiresAt);
