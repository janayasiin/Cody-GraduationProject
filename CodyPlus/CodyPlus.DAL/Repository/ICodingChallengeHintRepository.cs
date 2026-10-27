using CodyPlus.DAL.Models;

namespace CodyPlus.DAL.Repository;

public interface ICodingChallengeHintRepository
{
    Task<CodingChallengeHintReservation> ReserveAsync(string userId, int activityId, Guid requestId,
        DateTimeOffset now, DateTimeOffset expiresAt, Guid reservationId,
        CancellationToken cancellationToken = default);
    Task<List<CodingChallengeHint>> GetGeneratedAsync(string userId, int activityId,
        CancellationToken cancellationToken = default);
    Task<bool> HasActiveReservationAsync(string userId, int activityId, DateTimeOffset now,
        CancellationToken cancellationToken = default);
    Task<CodingChallengeHint?> CompleteReservationAsync(int hintId, Guid reservationId, string userId,
        int activityId, Guid requestId, string hintText, DateTimeOffset generatedAt,
        CancellationToken cancellationToken = default);
    Task ReleaseReservationAsync(int hintId, Guid reservationId, CancellationToken cancellationToken = default);
}

public enum CodingChallengeHintReservationStatus
{
    Reserved,
    ExistingPending,
    ExistingGenerated,
    LimitReached,
    LockUnavailable
}

public sealed record CodingChallengeHintReservation(
    CodingChallengeHintReservationStatus Status,
    CodingChallengeHint? Hint);
