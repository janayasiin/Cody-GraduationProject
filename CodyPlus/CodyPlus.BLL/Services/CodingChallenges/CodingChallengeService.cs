using CodyPlus.BLL.Services.StudentProgress;
using CodyPlus.DAL.DTOs.CodingChallenges;
using CodyPlus.DAL.DTOs.StudentProgress;
using CodyPlus.DAL.Models;
using CodyPlus.DAL.Repository;
using Microsoft.Extensions.Options;

namespace CodyPlus.BLL.Services.CodingChallenges;

public sealed class CodingChallengeService : ICodingChallengeService
{
    private readonly ICodingChallengeRepository _codingChallengeRepository;
    private readonly IStudentProgressService _studentProgressService;
    private readonly IJudge0Client _judge0Client;
    private readonly IGeminiHintClient _geminiHintClient;
    private readonly Judge0Options _judge0Options;

    public CodingChallengeService(ICodingChallengeRepository codingChallengeRepository,
        IStudentProgressService studentProgressService, IJudge0Client judge0Client,
        IGeminiHintClient geminiHintClient, IOptions<Judge0Options> judge0Options)
    {
        _codingChallengeRepository = codingChallengeRepository;
        _studentProgressService = studentProgressService;
        _judge0Client = judge0Client;
        _geminiHintClient = geminiHintClient;
        _judge0Options = judge0Options.Value;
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
                if (execution.Status != Judge0ExecutionStatus.Accepted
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

        try
        {
            var hint = await _geminiHintClient.GetHintAsync(challenge.Topic, challenge.ProblemStatement,
                request.SourceCode, cancellationToken);
            return new CodingChallengeResult<CodingChallengeHintResponse>
            {
                Status = CodingChallengeActionStatus.Success,
                Response = new CodingChallengeHintResponse { Hint = hint }
            };
        }
        catch (CodingChallengeProviderException)
        {
            return Result<CodingChallengeHintResponse>(CodingChallengeActionStatus.ProviderUnavailable);
        }
    }

    private async Task<(CodingChallengeActionStatus Status, ActivityProgressResponse? Activity)> CheckAccessAsync(
        string userId, int activityId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        var progress = await _studentProgressService.GetProgressAsync(userId, cancellationToken);
        var activity = progress.Stages.SelectMany(stage => stage.Activities)
            .SingleOrDefault(item => item.ActivityId == activityId);
        if (activity == null)
        {
            return (CodingChallengeActionStatus.ActivityNotFound, null);
        }
        if (activity.Type != ActivityType.CodingChallenge)
        {
            return (CodingChallengeActionStatus.NotCodingChallenge, activity);
        }
        if (!activity.IsUnlocked)
        {
            return (CodingChallengeActionStatus.Locked, activity);
        }
        if (activity.XpReward != 25)
        {
            throw new InvalidOperationException("The Coding Challenge activity reward is incorrectly configured.");
        }
        return (CodingChallengeActionStatus.Success, activity);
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
