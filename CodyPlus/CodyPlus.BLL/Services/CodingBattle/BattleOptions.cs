using CodyPlus.DAL.DTOs.CodingBattle;

namespace CodyPlus.BLL.Services.CodingBattle;

public sealed record BattleOptions
{
    public bool Enabled { get; init; } = false;
    public int RoundCount { get; init; } = 5;
    public int RoundDurationSeconds { get; init; } = 40;
    public int CountdownSeconds { get; init; } = 5;
    public int IntermissionSeconds { get; init; } = 3;
    public int FinalResultDelaySeconds { get; init; } = 3;
    public int MaxConcurrentRooms { get; init; } = 4;
    public int MaxQueuedStudents { get; init; } = 16;
    public int MaxInitializedConnections { get; init; } = 32;
    public int MaxPendingConnections { get; init; } = 8;
    public int InitializationTimeoutSeconds { get; init; } = 10;
    public int PreparationTimeoutSeconds { get; init; } = 30;
    public int PreparationFinalizeReserveSeconds { get; init; } = 2;
    public int MaxConcurrentPreparations { get; init; } = 1;
    public int ChatMaxCharacters { get; init; } = 200;
    public int ChatMessagesPerWindow { get; init; } = 5;
    public int ChatWindowSeconds { get; init; } = 10;
    public int InvocationsPerWindow { get; init; } = 30;
    public int InvocationWindowSeconds { get; init; } = 10;
    public int OutboundQueueCapacity { get; init; } = 32;
    public int RequestCacheCapacity { get; init; } = 128;
    public int RequestCacheSeconds { get; init; } = 600;
    public int TokenSafetyMarginSeconds { get; init; } = 30;
    public int GracefulSessionCloseSeconds { get; init; } = 5;
    public int FinishedRoomRetentionSeconds { get; init; } = 15;
    public int ShutdownTimeoutSeconds { get; init; } = 5;
    public int ControlReceiptSlotsPerConnection { get; init; } = 2;
    public int ControlOperationsPerWindow { get; init; } = 8;
    public int ControlWindowSeconds { get; init; } = 10;
    public int ControlGateTimeoutMilliseconds { get; init; } = 1000;
    public int MaximumReceiveMessageBytes { get; init; } = 8192;
    public int ClientTimeoutSeconds { get; init; } = 30;
    public int KeepAliveSeconds { get; init; } = 10;
    public int MaximumParallelInvocationsPerClient { get; init; } = 4;
    public int RequiredTokenSeconds => PreparationTimeoutSeconds + RemainingGameSeconds;
    internal int RemainingGameSeconds => CountdownSeconds + RoundCount * RoundDurationSeconds
        + (RoundCount - 1) * IntermissionSeconds + FinalResultDelaySeconds + TokenSafetyMarginSeconds;
    public BattleSettingsDto Settings => new(RoundCount, RoundDurationSeconds, CountdownSeconds,
        IntermissionSeconds, FinalResultDelaySeconds, ChatMaxCharacters, ChatMessagesPerWindow,
        ChatWindowSeconds, RequiredTokenSeconds);
    public void Validate()
    {
        static void Range(int n, int min, int max, string name)
        { if (n < min || n > max) throw new ArgumentOutOfRangeException(name); }
        Range(RoundCount, 1, 5, nameof(RoundCount)); Range(RoundDurationSeconds, 5, 40, nameof(RoundDurationSeconds));
        Range(CountdownSeconds, 1, 10, nameof(CountdownSeconds));
        if (IntermissionSeconds != 3 || FinalResultDelaySeconds != 3 || ControlReceiptSlotsPerConnection != 2)
            throw new ArgumentException("Battle presentation delays and control receipt slots do not match the approved policy.");
        Range(MaxConcurrentRooms, 1, 4, nameof(MaxConcurrentRooms)); Range(MaxQueuedStudents, 2, 16, nameof(MaxQueuedStudents));
        Range(MaxInitializedConnections, 2, 32, nameof(MaxInitializedConnections)); Range(MaxPendingConnections, 1, 8, nameof(MaxPendingConnections));
        Range(InitializationTimeoutSeconds, 1, 10, nameof(InitializationTimeoutSeconds));
        Range(PreparationTimeoutSeconds, 3, 30, nameof(PreparationTimeoutSeconds));
        Range(PreparationFinalizeReserveSeconds, 1, PreparationTimeoutSeconds - 1, nameof(PreparationFinalizeReserveSeconds));
        Range(MaxConcurrentPreparations, 1, 1, nameof(MaxConcurrentPreparations));
        Range(ChatMaxCharacters, 1, 200, nameof(ChatMaxCharacters)); Range(ChatMessagesPerWindow, 1, 5, nameof(ChatMessagesPerWindow));
        Range(ChatWindowSeconds, 1, 10, nameof(ChatWindowSeconds)); Range(InvocationsPerWindow, 1, 30, nameof(InvocationsPerWindow));
        Range(InvocationWindowSeconds, 1, 10, nameof(InvocationWindowSeconds)); Range(OutboundQueueCapacity, 1, 32, nameof(OutboundQueueCapacity));
        Range(RequestCacheCapacity, 1, 128, nameof(RequestCacheCapacity)); Range(RequestCacheSeconds, 1, 600, nameof(RequestCacheSeconds));
        Range(TokenSafetyMarginSeconds, 1, 30, nameof(TokenSafetyMarginSeconds)); Range(GracefulSessionCloseSeconds, 1, 5, nameof(GracefulSessionCloseSeconds));
        Range(FinishedRoomRetentionSeconds, 1, 15, nameof(FinishedRoomRetentionSeconds)); Range(ShutdownTimeoutSeconds, 1, 5, nameof(ShutdownTimeoutSeconds));
        Range(ControlOperationsPerWindow, 1, 8, nameof(ControlOperationsPerWindow)); Range(ControlWindowSeconds, 1, 10, nameof(ControlWindowSeconds));
        Range(ControlGateTimeoutMilliseconds, 1, 1000, nameof(ControlGateTimeoutMilliseconds));
        Range(MaximumReceiveMessageBytes, 256, 8192, nameof(MaximumReceiveMessageBytes));
        Range(ClientTimeoutSeconds, 2, 30, nameof(ClientTimeoutSeconds));
        Range(KeepAliveSeconds, 1, 10, nameof(KeepAliveSeconds));
        if (MaximumParallelInvocationsPerClient != 4 || ClientTimeoutSeconds < 2 * KeepAliveSeconds)
            throw new ArgumentException("Battle transport limits do not match the approved policy.");
    }
}
