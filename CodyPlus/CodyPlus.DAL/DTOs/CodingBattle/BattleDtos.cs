namespace CodyPlus.DAL.DTOs.CodingBattle;

public sealed record InitializeLobbyRequest(Guid RequestId);
public sealed record FindOpponentRequest(Guid RequestId);
public sealed record CancelSearchRequest(Guid RequestId, Guid QueueEntryId);
public sealed record SubmitAnswerRequest(Guid RequestId, Guid RoomId, Guid RoundId, string ChoiceId);
public sealed record SendChatRequest(Guid RequestId, Guid RoomId, string Text);
public sealed record LeaveBattleRequest(Guid RequestId, Guid RoomId);
public sealed record BattleError(string Code, string Message, int? RetryAfterMilliseconds = null);
public sealed record BattleReply<T>(Guid RequestId, bool Success, T? Data, BattleError? Error, string ServerTimeUtc) where T : class;
public sealed record BattleSettingsDto(int RoundCount, int RoundDurationSeconds, int CountdownSeconds,
    int IntermissionSeconds, int FinalResultDelaySeconds, int MaxChatCharacters, int ChatMessagesPerWindow,
    int ChatWindowSeconds, int MinimumAccessTokenLifetimeSeconds);
public sealed record BattleLobbyDto(Guid ConnectionSessionId, bool IsEligible, string StudentName, BattleSettingsDto Settings);
public sealed record QueueAdmissionDto(Guid QueueEntryId);
public sealed record QueueCancellationDto(Guid QueueEntryId);
public sealed record AnswerReceiptDto(Guid RoomId, Guid RoundId, string ChoiceId, string AcceptedAtUtc, bool IsDuplicate);
public sealed record ChatReceiptDto(Guid RoomId, Guid MessageId, string SentAtUtc);
public sealed record LeaveBattleReceiptDto(Guid RoomId, string Outcome);
public sealed record BattlePlayerDto(string PlayerId, string DisplayName);
public sealed record BattleScoreDto(string PlayerId, int Score);
public sealed record BattleChoiceDto(string ChoiceId, string Text);
public sealed record BattleQuestionDto(string QuestionId, string Concept, string Prompt, string SourceCode, IReadOnlyList<BattleChoiceDto> Choices);
public sealed record QueueStateDto(Guid QueueEntryId, string State, string? Reason);
public sealed record MatchFoundDto(Guid QueueEntryId, Guid RoomId, string YouPlayerId,
    IReadOnlyList<BattlePlayerDto> Players, BattleSettingsDto Settings, IReadOnlyList<BattleScoreDto> Scoreboard);
public sealed record BattlePreparingDto(Guid RoomId, string PreparationDeadlineUtc);
public sealed record CountdownDto(Guid RoomId, int CountdownSeconds, string BattleStartsAtUtc);
public sealed record RoundStartedDto(Guid RoomId, Guid RoundId, int RoundNumber, int TotalRounds,
    int RoundDurationSeconds, string OpenedAtUtc, string DeadlineUtc, BattleQuestionDto Question,
    IReadOnlyList<BattleScoreDto> Scoreboard);
public sealed record OpponentAnsweredDto(Guid RoomId, Guid RoundId, string OpponentPlayerId, bool Answered);
public sealed record BattleRoundPlayerResultDto(string PlayerId, string? ChoiceId, string Status, int PointsAwarded, int TotalScore);
public sealed record RoundClosedDto(Guid RoomId, Guid RoundId, int RoundNumber, int TotalRounds,
    string ClosedAtUtc, string CorrectChoiceId, string Explanation, IReadOnlyList<BattleRoundPlayerResultDto> Results,
    string? NextRoundStartsAtUtc, string? MatchResultAtUtc);
public sealed record MatchFinishedDto(Guid RoomId, string Outcome, string Reason, string? WinnerPlayerId,
    IReadOnlyList<BattleScoreDto> Scoreboard, string FinishedAtUtc);
public sealed record BattleCancelledDto(Guid RoomId, string Reason);
public sealed record ChatMessageDto(Guid RoomId, Guid MessageId, string SenderPlayerId, string SenderName, string Text, string SentAtUtc);
public sealed record SessionEndingDto(string Reason, string Message, string ClosesAtUtc);
// Event name is passed separately to the sink; the wire envelope has exactly these four fields.
public sealed record BattleEventEnvelope(Guid ConnectionSessionId, long Sequence, string ServerTimeUtc, object Data);
