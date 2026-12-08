using CodyPlus.DAL.DTOs.CodingBattle;

namespace CodyPlus.BLL.Services.CodingBattle;

// All inputs to connection registration come from a future trusted transport adapter, never a client DTO.
public sealed record BattleConnectionTicket(string ConnectionId, string UserId, DateTimeOffset ExpiresAt, string SecurityStamp)
{
    public override string ToString() => "BattleConnectionTicket (private validated identity)";
}
public sealed record BattleConnectionHandle(string ConnectionId, Guid Generation);
public sealed record BattleAccess(bool AccountAvailable, bool HasUserRole, bool IsEligible, string StudentName);
public interface IBattleAccessChecks
{
    Task<BattleAccess> CheckAsync(BattleConnectionTicket identity, CancellationToken cancellationToken);
}
public interface IBattleEventSink
{
    // Must only enqueue without blocking or performing I/O. False means bounded egress overflow/failure.
    bool TryPublish(string connectionId, string eventName, BattleEventEnvelope envelope);
}
public sealed record BattlePreparationRequest(Guid RoomId, int RoundCount);
public interface IBattleQuestionPreparer
{
    // A future provider pipeline supplies already validated and server-shuffled questions. Phase 3.1 uses fakes only.
    Task<IReadOnlyList<BattlePreparedQuestion>> PrepareAsync(BattlePreparationRequest request, CancellationToken cancellationToken);
}
// Internal preparation capability; no public Hub/JSON contract changes.
public interface IBattleFallbackPreparer
{
    Task<IReadOnlyList<BattlePreparedQuestion>> PrepareFallbackAsync(BattlePreparationRequest request, CancellationToken cancellationToken);
}
public interface IBattleAvailability { bool IsAvailable { get; } }
// This private-side type is NEVER an event DTO. A defensive copy is taken before opening a room.
public sealed record BattlePreparedQuestion(string QuestionId, string Concept, string Prompt, string SourceCode,
    IReadOnlyList<BattleChoiceDto> Choices, string CorrectChoiceId, string Explanation);
public sealed record BattleCoreSnapshot(int Connections, int InitializedConnections, int QueuedStudents,
    int Rooms, int RunningTasks, int BackgroundFailures);
