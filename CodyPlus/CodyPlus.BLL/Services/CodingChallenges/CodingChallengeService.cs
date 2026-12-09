using CodyPlus.BLL.Services.StudentProgress;
using CodyPlus.BLL.Services.CodingChallenges.Advisory;
using CodyPlus.DAL.DTOs.CodingChallenges;
using CodyPlus.DAL.DTOs.StudentProgress;
using CodyPlus.DAL.Models;
using CodyPlus.DAL.Repository;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging;

namespace CodyPlus.BLL.Services.CodingChallenges;

public sealed class CodingChallengeService : ICodingChallengeService
{
    private readonly ICodingChallengeRepository _codingChallengeRepository;
    private readonly ICodingChallengeHintRepository _codingChallengeHintRepository;
    private readonly IStudentProgressService _studentProgressService;
    private readonly IJudge0Client _judge0Client;
    private readonly IGeminiHintClient _geminiHintClient;
    private readonly Judge0Options _judge0Options;
    private readonly CodingChallengeAdvisoryOptions? _advisoryOptions;
    private readonly ICodingChallengeAdvisoryValidator? _advisoryValidator;
    private readonly ILogger<CodingChallengeService>? _logger;

    public CodingChallengeService(ICodingChallengeRepository codingChallengeRepository,
        ICodingChallengeHintRepository codingChallengeHintRepository,
        IStudentProgressService studentProgressService, IJudge0Client judge0Client,
        IGeminiHintClient geminiHintClient, IOptions<Judge0Options> judge0Options,
        IOptions<CodingChallengeAdvisoryOptions>? advisoryOptions = null,
        ICodingChallengeAdvisoryValidator? advisoryValidator = null,
        ILogger<CodingChallengeService>? logger = null)
    {
        _codingChallengeRepository = codingChallengeRepository;
        _codingChallengeHintRepository = codingChallengeHintRepository;
        _studentProgressService = studentProgressService;
        _judge0Client = judge0Client;
        _geminiHintClient = geminiHintClient;
        _judge0Options = judge0Options.Value;
        _advisoryOptions = advisoryOptions?.Value;
        _advisoryValidator = advisoryValidator;
        _logger = logger;
    }

    public async Task<CodingChallengeResult<CodingChallengeResponse>> GetAsync(string userId, int activityId,
        CancellationToken cancellationToken)
    {
        var access = await CheckAccessAsync(userId, activityId, cancellationToken);
        if (access.Status != CodingChallengeActionStatus.Success)
        {
            return Result<CodingChallengeResponse>(access.Status);
        }
        var challenge = await _codingChallengeRepository.GetByActivityIdAsync(activityId, cancellationToken);
        if (challenge == null || !HasValidTestCases(challenge))
        {
            return Result<CodingChallengeResponse>(CodingChallengeActionStatus.NotConfigured);
        }
        return new CodingChallengeResult<CodingChallengeResponse>
        {
            Status = CodingChallengeActionStatus.Success,
            Response = new CodingChallengeResponse
            {
                ActivityId = challenge.ActivityId,
                Topic = challenge.Topic,
                ProblemStatement = challenge.ProblemStatement,
                StarterCode = challenge.StarterCode,
                PublicExamples = challenge.TestCases.Where(testCase => !testCase.IsHidden)
                    .OrderBy(testCase => testCase.Order)
                    .Select(testCase => new CodingChallengeExampleResponse
                    {
                        Order = testCase.Order,
                        Input = testCase.Input
                    }).ToList()
            }
        };
    }

    public async Task<CodingChallengeResult<CodeRunResponse>> RunAsync(string userId, int activityId,
        RunCodeRequest request, CancellationToken cancellationToken)
    {
        var access = await CheckAccessAsync(userId, activityId, cancellationToken);
        if (access.Status != CodingChallengeActionStatus.Success)
        {
            return Result<CodeRunResponse>(access.Status);
        }
        var challenge = await _codingChallengeRepository.GetByActivityIdAsync(activityId, cancellationToken);
        if (challenge == null || !HasValidTestCases(challenge))
        {
            return Result<CodeRunResponse>(CodingChallengeActionStatus.NotConfigured);
        }
        if (!IsValidSource(request.SourceCode) || (request.Stdin?.Length ?? 0) > _judge0Options.MaxInputCharacters)
        {
            return Result<CodeRunResponse>(CodingChallengeActionStatus.InvalidRequest);
        }

        try
        {
            var execution = await _judge0Client.ExecuteAsync(request.SourceCode, request.Stdin, cancellationToken);
            var status = execution.Status switch
            {
                Judge0ExecutionStatus.Accepted => CodingChallengeActionStatus.Success,
                Judge0ExecutionStatus.WrongAnswer => CodingChallengeActionStatus.Rejected,
                Judge0ExecutionStatus.CompilationError => CodingChallengeActionStatus.CompilationError,
                Judge0ExecutionStatus.TimeLimitExceeded => CodingChallengeActionStatus.TimeLimitExceeded,
                Judge0ExecutionStatus.RuntimeError => CodingChallengeActionStatus.RuntimeError,
                _ => CodingChallengeActionStatus.ProviderUnavailable
            };
            return new CodingChallengeResult<CodeRunResponse>
            {
                Status = status,
                Response = new CodeRunResponse
                {
                    Status = execution.Status.ToString(),
                    Stdout = execution.Stdout,
                    Stderr = execution.Stderr,
                    CompileOutput = execution.CompileOutput,
                    ExecutionTime = execution.ExecutionTime,
                    MemoryKb = execution.MemoryKb
                }
            };
        }
        catch (CodingChallengeProviderException)
        {
            return Result<CodeRunResponse>(CodingChallengeActionStatus.ProviderUnavailable);
        }
    }

    public async Task<CodingChallengeResult<CodingChallengeEvaluationResponse>> EvaluateAsync(string userId,
        int activityId, EvaluateCodingChallengeRequest request, CancellationToken cancellationToken)
    {
        var access = await CheckAccessAsync(userId, activityId, cancellationToken);
        if (access.Status != CodingChallengeActionStatus.Success)
        {
            return Result<CodingChallengeEvaluationResponse>(access.Status);
        }
        if (access.Activity!.IsCompleted)
        {
            return EvaluationResult(CodingChallengeActionStatus.AlreadyCompleted, "AlreadyCompleted");
        }
        if (!IsValidSource(request.SourceCode))
        {
            return Result<CodingChallengeEvaluationResponse>(CodingChallengeActionStatus.InvalidRequest);
        }
        var mappedActivityId = access.StageOrder switch
        {
            2 => _advisoryOptions?.Stage2ActivityId,
            3 => _advisoryOptions?.Stage3ActivityId,
            4 => _advisoryOptions?.Stage4ActivityId,
            5 => _advisoryOptions?.Stage5ActivityId,
            _ => null
        };
        var isMappedChallenge = mappedActivityId == activityId;
        var requiresStructure = access.StageOrder switch
        {
            2 => _advisoryOptions?.MandatoryEnabled == true,
            3 => _advisoryOptions?.Stage3MandatoryEnabled == true,
            4 => _advisoryOptions?.Stage4MandatoryEnabled == true,
            5 => _advisoryOptions?.Stage5MandatoryEnabled == true,
            _ => false
        };
        if (requiresStructure && !isMappedChallenge)
        {
            return Result<CodingChallengeEvaluationResponse>(CodingChallengeActionStatus.NotConfigured);
        }
        var challenge = await _codingChallengeRepository.GetByActivityIdAsync(activityId, cancellationToken);
        if (challenge == null || !HasValidTestCases(challenge))
        {
            return Result<CodingChallengeEvaluationResponse>(CodingChallengeActionStatus.NotConfigured);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        try
        {
            foreach (var testCase in challenge.TestCases.OrderBy(item => item.Order))
            {
                var execution = await _judge0Client.ExecuteAsync(request.SourceCode, testCase.Input, timeout.Token);
                if (execution.Status == Judge0ExecutionStatus.ProviderError)
                {
                    return Result<CodingChallengeEvaluationResponse>(CodingChallengeActionStatus.ProviderUnavailable);
                }
                if (execution.Status != Judge0ExecutionStatus.Accepted || execution.StdoutTruncated
                    || !string.Equals(NormalizeOutput(execution.Stdout), NormalizeOutput(testCase.ExpectedOutput),
                        StringComparison.Ordinal))
                {
                    // Never reveal which test failed or any hidden test data.
                    return EvaluationResult(CodingChallengeActionStatus.Rejected, "Rejected");
                }
            }
        }
        catch (CodingChallengeProviderException)
        {
            return Result<CodingChallengeEvaluationResponse>(CodingChallengeActionStatus.ProviderUnavailable);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Result<CodingChallengeEvaluationResponse>(CodingChallengeActionStatus.ProviderUnavailable);
        }

        if (isMappedChallenge && (requiresStructure || _advisoryOptions?.Enabled == true))
        {
            var verdict = AnalyzeStage(access.StageOrder, request.SourceCode, cancellationToken);
            if (requiresStructure && verdict != CodingChallengeAdvisoryVerdict.Accepted)
            {
                return verdict == CodingChallengeAdvisoryVerdict.Rejected
                    ? EvaluationResult(CodingChallengeActionStatus.Rejected, "Rejected")
                    : new CodingChallengeResult<CodingChallengeEvaluationResponse>
                    {
                        Status = CodingChallengeActionStatus.StructuralInconclusive,
                        Response = new() { Status = nameof(CodingChallengeActionStatus.StructuralInconclusive) }
                    };
            }
        }

        var completion = await _studentProgressService.CompleteCodingChallengeAsync(userId, activityId, cancellationToken);
        if (completion == CodingChallengeCompletionStatus.Completed)
        {
            return EvaluationResult(CodingChallengeActionStatus.Completed, "Completed");
        }
        if (completion == CodingChallengeCompletionStatus.AlreadyCompleted)
        {
            return EvaluationResult(CodingChallengeActionStatus.AlreadyCompleted, "AlreadyCompleted");
        }
        if (completion == CodingChallengeCompletionStatus.ActivityNotFound)
        {
            return Result<CodingChallengeEvaluationResponse>(CodingChallengeActionStatus.ActivityNotFound);
        }
        if (completion == CodingChallengeCompletionStatus.NotCodingChallenge)
        {
            return Result<CodingChallengeEvaluationResponse>(CodingChallengeActionStatus.NotCodingChallenge);
        }
        if (completion == CodingChallengeCompletionStatus.Locked)
        {
            return Result<CodingChallengeEvaluationResponse>(CodingChallengeActionStatus.Locked);
        }
        throw new InvalidOperationException("Unexpected Coding Challenge completion status.");
    }

    public async Task<CodingChallengeResult<CodingChallengeHintResponse>> GetHintAsync(string userId,
        int activityId, CodingChallengeHintRequest request, CancellationToken cancellationToken)
    {
        var access = await CheckAccessAsync(userId, activityId, cancellationToken);
        if (access.Status != CodingChallengeActionStatus.Success)
        {
            return Result<CodingChallengeHintResponse>(access.Status);
        }
        var challenge = await _codingChallengeRepository.GetByActivityIdAsync(activityId, cancellationToken);
        if (challenge == null || !HasValidTestCases(challenge))
        {
            return Result<CodingChallengeHintResponse>(CodingChallengeActionStatus.NotConfigured);
        }
        if (!IsValidSource(request.SourceCode))
        {
            return Result<CodingChallengeHintResponse>(CodingChallengeActionStatus.InvalidRequest);
        }

        if (!request.RequestId.HasValue || request.RequestId.Value == Guid.Empty)
        {
            return Result<CodingChallengeHintResponse>(CodingChallengeActionStatus.InvalidRequest);
        }
        var requestId = request.RequestId.Value;

        var now = DateTimeOffset.UtcNow;
        var reservationId = Guid.NewGuid();
        var reservation = await _codingChallengeHintRepository.ReserveAsync(userId, activityId, requestId,
            now, now.AddMinutes(2), reservationId, cancellationToken);
        var previousHints = await _codingChallengeHintRepository.GetGeneratedAsync(userId, activityId,
            cancellationToken);
        var hintsUsed = previousHints.Count;
        if (reservation.Status == CodingChallengeHintReservationStatus.LimitReached)
        {
            return HintStatus(CodingChallengeActionStatus.HintLimitReached, 3);
        }
        if (reservation.Status == CodingChallengeHintReservationStatus.ExistingPending)
        {
            return HintStatus(CodingChallengeActionStatus.HintGenerationInProgress, hintsUsed);
        }
        if (reservation.Status == CodingChallengeHintReservationStatus.LockUnavailable)
        {
            return HintStatus(CodingChallengeActionStatus.HintReservationUnavailable, hintsUsed);
        }
        if (reservation.Status == CodingChallengeHintReservationStatus.ExistingGenerated)
        {
            var existing = reservation.Hint!;
            return new CodingChallengeResult<CodingChallengeHintResponse>
            {
                Status = CodingChallengeActionStatus.Success,
                Response = CreateHintResponse(existing.HintText!, existing.HintNumber, hintsUsed, requestId)
            };
        }

        var reservedHint = reservation.Hint!;
        var generatedSuccessfully = false;

        try
        {
            var hint = await _geminiHintClient.GetHintAsync(challenge.Topic, challenge.ProblemStatement,
                request.SourceCode, reservedHint.HintNumber,
                previousHints.Select(item => item.HintText!).ToList(), cancellationToken);
            var completedHint = await _codingChallengeHintRepository.CompleteReservationAsync(reservedHint.Id,
                reservationId, userId, activityId, requestId, hint, DateTimeOffset.UtcNow, cancellationToken);
            if (completedHint == null)
            {
                return HintStatus(CodingChallengeActionStatus.HintGenerationInProgress, hintsUsed);
            }
            generatedSuccessfully = true;
            var generatedHints = await _codingChallengeHintRepository.GetGeneratedAsync(userId, activityId,
                cancellationToken);
            return new CodingChallengeResult<CodingChallengeHintResponse>
            {
                Status = CodingChallengeActionStatus.Success,
                Response = CreateHintResponse(completedHint.HintText!, completedHint.HintNumber,
                    generatedHints.Count, requestId)
            };
        }
        catch (CodingChallengeProviderException)
        {
            await _codingChallengeHintRepository.ReleaseReservationAsync(reservedHint.Id, reservationId,
                CancellationToken.None);
            return Result<CodingChallengeHintResponse>(CodingChallengeActionStatus.ProviderUnavailable);
        }
        catch (OperationCanceledException)
        {
            if (!generatedSuccessfully)
            {
                await _codingChallengeHintRepository.ReleaseReservationAsync(reservedHint.Id, reservationId,
                    CancellationToken.None);
            }
            throw;
        }
        catch
        {
            if (!generatedSuccessfully)
            {
                await _codingChallengeHintRepository.ReleaseReservationAsync(reservedHint.Id, reservationId,
                    CancellationToken.None);
            }
            throw;
        }
    }

    public async Task<CodingChallengeResult<CodingChallengeHintHistoryResponse>> GetHintHistoryAsync(string userId,
        int activityId, CancellationToken cancellationToken)
    {
        var access = await CheckAccessAsync(userId, activityId, cancellationToken);
        if (access.Status != CodingChallengeActionStatus.Success)
        {
            return Result<CodingChallengeHintHistoryResponse>(access.Status);
        }
        var challenge = await _codingChallengeRepository.GetByActivityIdAsync(activityId, cancellationToken);
        if (challenge == null || !HasValidTestCases(challenge))
        {
            return Result<CodingChallengeHintHistoryResponse>(CodingChallengeActionStatus.NotConfigured);
        }
        var hints = await _codingChallengeHintRepository.GetGeneratedAsync(userId, activityId, cancellationToken);
        var pending = await _codingChallengeHintRepository.HasActiveReservationAsync(userId, activityId,
            DateTimeOffset.UtcNow, cancellationToken);
        return new CodingChallengeResult<CodingChallengeHintHistoryResponse>
        {
            Status = CodingChallengeActionStatus.Success,
            Response = new CodingChallengeHintHistoryResponse
            {
                HintsUsed = hints.Count,
                HintsRemaining = Math.Max(0, 3 - hints.Count),
                GenerationInProgress = pending,
                Hints = hints.Select(item => new CodingChallengeHintHistoryItemResponse
                {
                    HintNumber = item.HintNumber,
                    Hint = item.HintText!,
                    GeneratedAt = item.GeneratedAt!.Value
                }).ToList()
            }
        };
    }

    private static CodingChallengeHintResponse CreateHintResponse(string hint, int hintNumber, int hintsUsed,
        Guid requestId)
    {
        return new CodingChallengeHintResponse
        {
            Hint = hint,
            HintNumber = hintNumber,
            HintsUsed = hintsUsed,
            HintsRemaining = Math.Max(0, 3 - hintsUsed),
            RequestId = requestId
        };
    }

    private static CodingChallengeResult<CodingChallengeHintResponse> HintStatus(
        CodingChallengeActionStatus status, int hintsUsed)
    {
        return new CodingChallengeResult<CodingChallengeHintResponse>
        {
            Status = status,
            HintsUsed = hintsUsed,
            HintsRemaining = Math.Max(0, 3 - hintsUsed)
        };
    }

    private CodingChallengeAdvisoryVerdict AnalyzeStage(int stageOrder, string sourceCode, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_advisoryValidator is null)
        {
            return CodingChallengeAdvisoryVerdict.Inconclusive;
        }

        var category = "Analyzed";
        CodingChallengeAdvisoryVerdict verdict;
        try
        {
            verdict = stageOrder switch
            {
                2 => _advisoryValidator.Analyze(sourceCode, cancellationToken),
                3 => Stage3ConditionsValidator.Analyze(sourceCode, cancellationToken),
                4 => Stage4LoopsValidator.Analyze(sourceCode, cancellationToken),
                5 => Stage5ArraysValidator.Analyze(sourceCode, cancellationToken),
                _ => CodingChallengeAdvisoryVerdict.Inconclusive
            };
        }
        catch (Exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            verdict = CodingChallengeAdvisoryVerdict.Inconclusive;
            category = "AnalyzerError";
        }
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            _logger?.LogDebug("Stage 2 advisory validation: {Verdict} ({Category})", verdict, category);
        }
        catch (Exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Diagnostic sinks must not change grading.
        }
        cancellationToken.ThrowIfCancellationRequested();
        return verdict;
    }

    private async Task<(CodingChallengeActionStatus Status, ActivityProgressResponse? Activity, int StageOrder)> CheckAccessAsync(
        string userId, int activityId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        var progress = await _studentProgressService.GetProgressAsync(userId, cancellationToken);
        var (activity, stageOrder) = progress.Stages
            .SelectMany(stage => stage.Activities, (stage, item) => (Activity: item, StageOrder: stage.Order))
            .SingleOrDefault(item => item.Activity.ActivityId == activityId);
        if (activity == null)
        {
            return (CodingChallengeActionStatus.ActivityNotFound, null, 0);
        }
        if (activity.Type != ActivityType.CodingChallenge)
        {
            return (CodingChallengeActionStatus.NotCodingChallenge, activity, stageOrder);
        }
        if (!activity.IsUnlocked)
        {
            return (CodingChallengeActionStatus.Locked, activity, stageOrder);
        }
        if (activity.XpReward != 25)
        {
            throw new InvalidOperationException("The Coding Challenge activity reward is incorrectly configured.");
        }
        return (CodingChallengeActionStatus.Success, activity, stageOrder);
    }

    private bool IsValidSource(string sourceCode)
    {
        return !string.IsNullOrWhiteSpace(sourceCode) && sourceCode.Length <= _judge0Options.MaxSourceCodeCharacters;
    }

    private bool HasValidTestCases(CodingChallenge challenge)
    {
        var ordered = challenge.TestCases.OrderBy(testCase => testCase.Order).ToList();
        return ordered.Count > 0 && ordered.Count <= _judge0Options.MaxTestCases
            && ordered.Select(testCase => testCase.Order).SequenceEqual(Enumerable.Range(1, ordered.Count))
            && ordered.All(testCase => testCase.Input.Length <= _judge0Options.MaxInputCharacters
                && testCase.ExpectedOutput.Length <= _judge0Options.MaxOutputCharacters);
    }

    private static string NormalizeOutput(string? output)
    {
        return (output ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n').TrimEnd();
    }

    private static CodingChallengeResult<T> Result<T>(CodingChallengeActionStatus status)
    {
        return new CodingChallengeResult<T> { Status = status };
    }

    private static CodingChallengeResult<CodingChallengeEvaluationResponse> EvaluationResult(
        CodingChallengeActionStatus status, string responseStatus)
    {
        return new CodingChallengeResult<CodingChallengeEvaluationResponse>
        {
            Status = status,
            Response = new CodingChallengeEvaluationResponse { Status = responseStatus, CompletionStatus = responseStatus }
        };
    }
}
