using System.Security.Cryptography;
using CodyPlus.BLL.Services.StudentProgress;
using CodyPlus.DAL.DTOs.Puzzles;
using CodyPlus.DAL.Models;
using CodyPlus.DAL.Repository;

namespace CodyPlus.BLL.Services.Puzzles;

public class PuzzleService : IPuzzleService
{
    private readonly IPuzzleRepository _puzzleRepository;
    private readonly IStudentProgressService _studentProgressService;
    private readonly IUserActivityProgressRepository _progressRepository;

    public PuzzleService(IPuzzleRepository puzzleRepository, IStudentProgressService studentProgressService,
        IUserActivityProgressRepository progressRepository)
    {
        _puzzleRepository = puzzleRepository;
        _studentProgressService = studentProgressService;
        _progressRepository = progressRepository;
    }

    public async Task<PuzzleResult<PuzzleResponse>> GetAsync(string userId, int activityId, CancellationToken cancellationToken)
    {
        var status = await CheckActivityAsync(userId, activityId, cancellationToken);
        if (status != PuzzleStatus.Success)
        {
            return new() { Status = status };
        }
        var questions = await _puzzleRepository.GetQuestionsAsync(activityId, cancellationToken);
        if (questions.Count == 0)
        {
            return new() { Status = PuzzleStatus.NotConfigured };
        }
        ValidateQuestions(questions);
        var solved = await _puzzleRepository.GetSolvedQuestionIdsAsync(userId, activityId, cancellationToken);
        var response = new PuzzleResponse
        {
            ActivityId = activityId, XpReward = 15,
            IsCompleted = await _progressRepository.HasCompletedActivityAsync(userId, activityId, cancellationToken)
        };
        foreach (var question in questions)
        {
            var blocks = question.Blocks.Select(block => new PuzzleBlockResponse { Id = block.Id, Code = block.Code }).ToArray();
            RandomNumberGenerator.Shuffle(blocks.AsSpan());
            response.Questions.Add(new PuzzleQuestionResponse
            {
                Id = question.Id, Order = question.Order, Title = question.Title,
                IsSolved = solved.Contains(question.Id), Blocks = blocks.ToList()
            });
        }
        return new() { Status = PuzzleStatus.Success, Response = response };
    }

    public Task<PuzzleResult<PuzzleSubmissionResponse>> SubmitAsync(string userId, int activityId, int questionId,
        SubmitPuzzleRequest request, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        return _puzzleRepository.WithSubmissionLockAsync(userId, activityId, async token =>
        {
            var status = await CheckActivityAsync(userId, activityId, token);
            if (status != PuzzleStatus.Success)
            {
                return new PuzzleResult<PuzzleSubmissionResponse> { Status = status };
            }
            var questions = await _puzzleRepository.GetQuestionsAsync(activityId, token);
            if (questions.Count == 0)
            {
                return new() { Status = PuzzleStatus.NotConfigured };
            }
            ValidateQuestions(questions);
            var question = questions.SingleOrDefault(item => item.Id == questionId);
            if (question == null)
            {
                return new() { Status = PuzzleStatus.QuestionNotFound };
            }
            var ids = request.OrderedBlockIds;
            if (ids == null || ids.Count != question.Blocks.Count || ids.Distinct().Count() != ids.Count
                || !ids.ToHashSet().SetEquals(question.Blocks.Select(block => block.Id)))
            {
                return new() { Status = PuzzleStatus.InvalidBlocks };
            }
            var solved = await _puzzleRepository.GetSolvedQuestionIdsAsync(userId, activityId, token);
            var completed = await _progressRepository.HasCompletedActivityAsync(userId, activityId, token);
            var response = new PuzzleSubmissionResponse
            {
                TotalQuestionsCount = questions.Count, SolvedQuestionsCount = questions.Count(item => solved.Contains(item.Id)),
                ActivityCompleted = completed
            };
            if (completed)
            {
                response.Status = "AlreadyCompleted";
            }
            else
            {
                if (!solved.Contains(questionId))
                {
                    if (!ids.SequenceEqual(question.Blocks.OrderBy(block => block.CorrectOrder).Select(block => block.Id)))
                    {
                        response.Status = "Incorrect";
                        return new() { Status = PuzzleStatus.Success, Response = response };
                    }
                    await _puzzleRepository.AddSolutionAsync(userId, questionId, token);
                    solved.Add(questionId);
                    response.Status = "Correct";
                }
                else
                {
                    response.Status = "AlreadySolved";
                }
                response.SolvedQuestionsCount = questions.Count(item => solved.Contains(item.Id));
                if (questions.All(item => solved.Contains(item.Id)))
                {
                    await _progressRepository.TryCreateAsync(new UserActivityProgress
                    {
                        UserId = userId, ActivityId = activityId, CompletedAt = DateTimeOffset.UtcNow
                    }, token);
                    response.Status = "ActivityCompleted";
                    response.ActivityCompleted = true;
                }
            }
            return new() { Status = PuzzleStatus.Success, Response = response };
        }, cancellationToken);
    }

    private async Task<PuzzleStatus> CheckActivityAsync(string userId, int activityId, CancellationToken cancellationToken)
    {
        var progress = await _studentProgressService.GetProgressAsync(userId, cancellationToken);
        var activity = progress.Stages.SelectMany(stage => stage.Activities).SingleOrDefault(item => item.ActivityId == activityId);
        if (activity == null) { return PuzzleStatus.ActivityNotFound; }
        if (activity.Type != ActivityType.Puzzle) { return PuzzleStatus.NotPuzzle; }
        if (!activity.IsUnlocked) { return PuzzleStatus.Locked; }
        if (activity.XpReward != 15)
        {
            throw new InvalidOperationException("The Puzzle activity reward is incorrectly configured.");
        }
        return PuzzleStatus.Success;
    }

    private static void ValidateQuestions(List<PuzzleQuestion> questions)
    {
        if (!questions.Select(question => question.Order).SequenceEqual(Enumerable.Range(1, questions.Count))
            || questions.Any(question => question.Blocks.Count is < 2 or > 100
                || !question.Blocks.OrderBy(block => block.CorrectOrder).Select(block => block.CorrectOrder)
                    .SequenceEqual(Enumerable.Range(1, question.Blocks.Count))))
        {
            throw new InvalidOperationException("The Puzzle question catalog is incorrectly configured.");
        }
    }
}
