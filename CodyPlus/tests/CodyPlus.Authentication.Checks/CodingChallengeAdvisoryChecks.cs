using System.Collections.Concurrent;
using CodyPlus.BLL.Services.CodingChallenges;
using CodyPlus.BLL.Services.CodingChallenges.Advisory;
using CodyPlus.BLL.Services.StudentProgress;
using CodyPlus.DAL.Data;
using CodyPlus.DAL.DTOs.CodingChallenges;
using CodyPlus.DAL.Models;
using CodyPlus.DAL.Repository;
using CodyPlus.PL.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;

internal static partial class CodingChallengeChecks
{
    private static void CheckStage3ConditionsValidator()
    {
        const string prefix = "#include <iostream>\nint main(){";
        (string Name, string Code, CodingChallengeAdvisoryVerdict Expected)[] cases =
        [
            ("canonical branches", prefix + "int points=70;if(points>=50){std::cout<<\"Gold\";}else{std::cout<<\"Bronze\";}return 0;}", CodingChallengeAdvisoryVerdict.Accepted),
            ("reversed comparison", prefix + "int score=70;if(50<=score){cout<<\"Gold\";}else{cout<<\"Bronze\";}return 0;}", CodingChallengeAdvisoryVerdict.Accepted),
            ("inverse condition with swapped branches", prefix + "int points=70;if(points<50){cout<<\"Bronze\";}else{cout<<\"Gold\";}return 0;}", CodingChallengeAdvisoryVerdict.Accepted),
            ("inverse condition with reversed operands", prefix + "int score=70;if(50>score){std::cout<<\"Bronze\";}else{std::cout<<\"Gold\";}return 0;}", CodingChallengeAdvisoryVerdict.Accepted),
            ("unreachable if/else with wide-output bypass", prefix + "int points=70;if(false){if(points>=50){std::cout<<\"Gold\";}else{std::cout<<\"Bronze\";}}std::wcout<<L\"Gold\";return 0;}", CodingChallengeAdvisoryVerdict.Inconclusive),
            ("unmodeled wide output alongside valid if/else", prefix + "int points=70;if(points>=50){std::cout<<\"Gold\";}else{std::cout<<\"Bronze\";}std::wcout<<L\"\";return 0;}", CodingChallengeAdvisoryVerdict.Inconclusive),
            ("hardcoded Gold", prefix + "int points=70;std::cout<<\"Gold\";return 0;}", CodingChallengeAdvisoryVerdict.Rejected),
            ("condition disconnected from value", prefix + "int points=70;int other=70;if(other>=50){cout<<\"Gold\";}else{cout<<\"Bronze\";}return 0;}", CodingChallengeAdvisoryVerdict.Rejected),
            ("duplicate 70 binding cannot replace points", prefix + "int points=70;int candidate=70;if(candidate>=50){cout<<\"Gold\";}else{cout<<\"Bronze\";}return 0;}", CodingChallengeAdvisoryVerdict.Rejected),
            ("wrong branch outputs", prefix + "int points=70;if(points>=50){cout<<\"Bronze\";}else{cout<<\"Gold\";}return 0;}", CodingChallengeAdvisoryVerdict.Rejected),
            ("inverse condition with incorrect branch outputs", prefix + "int points=70;if(points<50){cout<<\"Gold\";}else{cout<<\"Bronze\";}return 0;}", CodingChallengeAdvisoryVerdict.Rejected),
            ("inverse condition with wrong threshold", prefix + "int points=70;if(points<49){cout<<\"Bronze\";}else{cout<<\"Gold\";}return 0;}", CodingChallengeAdvisoryVerdict.Rejected),
            ("constant condition", prefix + "int points=70;if(70>=50){cout<<\"Gold\";}else{cout<<\"Bronze\";}return 0;}", CodingChallengeAdvisoryVerdict.Rejected),
            ("extra unconditional output", prefix + "int points=70;if(points>=50){cout<<\"Gold\";}else{cout<<\"Bronze\";}cout<<\"Gold\";return 0;}", CodingChallengeAdvisoryVerdict.Rejected),
            ("missing else", prefix + "int points=70;if(points>=50){cout<<\"Gold\";}return 0;}", CodingChallengeAdvisoryVerdict.Rejected)
        ];
        foreach (var item in cases)
        {
            var actual = Stage3ConditionsValidator.Analyze(item.Code, CancellationToken.None);
            if (actual != item.Expected) throw new InvalidOperationException($"Stage 3 validator failed case: {item.Name} ({actual}).");
            Console.WriteLine($"PASS: Stage 3 structural validation — {item.Name}");
        }
        var cancelled = new CancellationToken(true);
        try { Stage3ConditionsValidator.Analyze(prefix, cancelled); throw new InvalidOperationException("Stage 3 validator ignored cancellation."); }
        catch (OperationCanceledException) { Console.WriteLine("PASS: Stage 3 validation honors cancellation"); }
    }

    private static void CheckStage4LoopsValidator()
    {
        const string prefix = "#include <iostream>\nint main(){";
        (string Name, string Code, CodingChallengeAdvisoryVerdict Expected)[] cases =
        [
            ("canonical zero-based loop", prefix + "for(int i=0;i<5;i++){cout<<\"Gold\"<<endl;}return 0;}", CodingChallengeAdvisoryVerdict.Accepted),
            ("counter declared before loop", prefix + "int i=0;for(;i<5;i++){cout<<\"Gold\"<<endl;}return 0;}", CodingChallengeAdvisoryVerdict.Accepted),
            ("one-based pre-increment loop", prefix + "for(int count=1;count<=5;++count){std::cout<<\"Gold\"<<'\\n';}return 0;}", CodingChallengeAdvisoryVerdict.Accepted),
            ("descending loop", prefix + "for(int n=5;n>0;--n){cout<<\"Gold\"<<endl;}return 0;}", CodingChallengeAdvisoryVerdict.Accepted),
            ("equivalent assignment update", prefix + "for(int step=0;5>step;step=step+1){std::cout<<\"Gold\\n\";}return 0;}", CodingChallengeAdvisoryVerdict.Accepted),
            ("terminating not-equal loop", prefix + "for(int i=0;i!=5;++i){cout<<\"Gold\"<<endl;}return 0;}", CodingChallengeAdvisoryVerdict.Accepted),
            ("unreachable for-loop with wide-output bypass", prefix + "if(false){for(int i=0;i<5;++i){std::cout<<\"Gold\"<<std::endl;}}int i=0;while(i<5){std::wcout<<L\"Gold\"<<std::endl;++i;}return 0;}", CodingChallengeAdvisoryVerdict.Inconclusive),
            ("unmodeled wide output alongside valid for-loop", prefix + "for(int i=0;i<5;++i){std::cout<<\"Gold\"<<std::endl;}std::wcout<<L\"\";return 0;}", CodingChallengeAdvisoryVerdict.Inconclusive),
            ("manual repeated output", prefix + "cout<<\"Gold\"<<endl;cout<<\"Gold\"<<endl;cout<<\"Gold\"<<endl;cout<<\"Gold\"<<endl;cout<<\"Gold\"<<endl;return 0;}", CodingChallengeAdvisoryVerdict.Rejected),
            ("unused loop with manual output", prefix + "for(int i=0;i<5;i++){}cout<<\"Gold\"<<endl;cout<<\"Gold\"<<endl;cout<<\"Gold\"<<endl;cout<<\"Gold\"<<endl;cout<<\"Gold\"<<endl;return 0;}", CodingChallengeAdvisoryVerdict.Rejected),
            ("four-iteration loop", prefix + "for(int i=0;i<4;i++){cout<<\"Gold\"<<endl;}return 0;}", CodingChallengeAdvisoryVerdict.Rejected),
            ("six-iteration loop", prefix + "for(int i=0;i<=5;i++){cout<<\"Gold\"<<endl;}return 0;}", CodingChallengeAdvisoryVerdict.Rejected),
            ("disconnected loop condition", prefix + "for(int i=0;other<5;i++){cout<<\"Gold\"<<endl;}return 0;}", CodingChallengeAdvisoryVerdict.Rejected),
            ("unrelated update variable", prefix + "for(int i=0;i<5;j++){cout<<\"Gold\"<<endl;}return 0;}", CodingChallengeAdvisoryVerdict.Rejected),
            ("two outputs per iteration", prefix + "for(int i=0;i<5;i++){cout<<\"Gold\"<<endl;cout<<\"Gold\"<<endl;}return 0;}", CodingChallengeAdvisoryVerdict.Rejected),
            ("output lacks line break", prefix + "for(int i=0;i<5;i++){cout<<\"Gold\";}return 0;}", CodingChallengeAdvisoryVerdict.Rejected),
            ("wrong printed value", prefix + "for(int i=0;i<5;i++){cout<<\"Bronze\"<<endl;}return 0;}", CodingChallengeAdvisoryVerdict.Rejected),
            ("uninitialized external counter", prefix + "int i;for(;i<5;i++){cout<<\"Gold\"<<endl;}return 0;}", CodingChallengeAdvisoryVerdict.Rejected),
            ("unrelated external initialization", prefix + "int j=0;for(;i<5;i++){cout<<\"Gold\"<<endl;}return 0;}", CodingChallengeAdvisoryVerdict.Rejected),
            ("external counter with incorrect initial value", prefix + "int i=2;for(;i<5;i++){cout<<\"Gold\"<<endl;}return 0;}", CodingChallengeAdvisoryVerdict.Rejected),
            ("external counter reassigned before loop", prefix + "int i=0;i=1;for(;i<5;i++){cout<<\"Gold\"<<endl;}return 0;}", CodingChallengeAdvisoryVerdict.Rejected)
        ];
        foreach (var item in cases)
        {
            var actual = Stage4LoopsValidator.Analyze(item.Code, CancellationToken.None);
            if (actual != item.Expected) throw new InvalidOperationException($"Stage 4 validator failed case: {item.Name} ({actual}).");
            Console.WriteLine($"PASS: Stage 4 structural validation — {item.Name}");
        }
        var cancelled = new CancellationToken(true);
        try { Stage4LoopsValidator.Analyze(prefix, cancelled); throw new InvalidOperationException("Stage 4 validator ignored cancellation."); }
        catch (OperationCanceledException) { Console.WriteLine("PASS: Stage 4 validation honors cancellation"); }
    }

    private static void CheckStage5ArraysValidator()
    {
        const string prefix = "#include <iostream>\nint main(){";
        (string Name, string Code, CodingChallengeAdvisoryVerdict Expected)[] cases =
        [
            ("canonical fixed-size array", prefix + "int numbers[5]={5,10,15,20,25};cout<<numbers[2];return 0;}", CodingChallengeAdvisoryVerdict.Accepted),
            ("deduced array size and line break", prefix + "int values[]={5,10,15,20,25};std::cout<<values[2]<<std::endl;return 0;}", CodingChallengeAdvisoryVerdict.Accepted),
            ("const array and copied element", prefix + "const int data[5]{5,10,15,20,25};int third=data[2];cout<<third;return 0;}", CodingChallengeAdvisoryVerdict.Accepted),
            ("copied element used in nested scope", prefix + "int values[5]={5,10,15,20,25};int third=values[2];{cout<<third;}return 0;}", CodingChallengeAdvisoryVerdict.Accepted),
            ("int const and trailing initializer comma", prefix + "int const marks[5]={5,10,15,20,25,};cout<<marks[2]<<'\\n';return 0;}", CodingChallengeAdvisoryVerdict.Accepted),
            ("unreachable array access with wide-output bypass", prefix + "if(false){int values[5]={5,10,15,20,25};std::cout<<values[2];}std::wcout<<15;return 0;}", CodingChallengeAdvisoryVerdict.Inconclusive),
            ("unmodeled wide output alongside valid array access", prefix + "int values[5]={5,10,15,20,25};std::cout<<values[2];std::wcout<<L\"\";return 0;}", CodingChallengeAdvisoryVerdict.Inconclusive),
            ("hardcoded output with unused required array", prefix + "int values[5]={5,10,15,20,25};cout<<15;return 0;}", CodingChallengeAdvisoryVerdict.Rejected),
            ("hardcoded output without an array", prefix + "cout<<15;return 0;}", CodingChallengeAdvisoryVerdict.Rejected),
            ("wrong array values", prefix + "int values[5]={5,10,14,20,25};cout<<values[2];return 0;}", CodingChallengeAdvisoryVerdict.Rejected),
            ("wrong element index", prefix + "int values[5]={5,10,15,20,25};cout<<values[1];return 0;}", CodingChallengeAdvisoryVerdict.Rejected),
            ("unrelated array is printed", prefix + "int values[5]={5,10,15,20,25};int other[5]={1,2,3,4,5};cout<<other[2];return 0;}", CodingChallengeAdvisoryVerdict.Rejected),
            ("expected array unused", prefix + "int values[5]={5,10,15,20,25};int third=15;cout<<third;return 0;}", CodingChallengeAdvisoryVerdict.Rejected),
            ("array element disconnected from output", prefix + "int values[5]={5,10,15,20,25};int third=values[2];cout<<values[1];return 0;}", CodingChallengeAdvisoryVerdict.Rejected),
            ("index is not the required literal", prefix + "int values[5]={5,10,15,20,25};int index=2;cout<<values[index];return 0;}", CodingChallengeAdvisoryVerdict.Rejected),
            ("duplicate matching arrays are ambiguous", prefix + "int first[5]={5,10,15,20,25};int second[5]={5,10,15,20,25};cout<<first[2];return 0;}", CodingChallengeAdvisoryVerdict.Rejected),
            ("shadowed copied element", prefix + "int values[5]={5,10,15,20,25};int third=values[2];{int third=15;cout<<third;}return 0;}", CodingChallengeAdvisoryVerdict.Rejected),
            ("copied element overwritten before output", prefix + "int values[5]={5,10,15,20,25};int third=values[2];third=15;cout<<third;return 0;}", CodingChallengeAdvisoryVerdict.Rejected)
        ];
        foreach (var item in cases)
        {
            var actual = Stage5ArraysValidator.Analyze(item.Code, CancellationToken.None);
            if (actual != item.Expected) throw new InvalidOperationException($"Stage 5 validator failed case: {item.Name} ({actual}).");
            Console.WriteLine($"PASS: Stage 5 structural validation — {item.Name}");
        }
        var cancelled = new CancellationToken(true);
        try { Stage5ArraysValidator.Analyze(prefix, cancelled); throw new InvalidOperationException("Stage 5 validator ignored cancellation."); }
        catch (OperationCanceledException) { Console.WriteLine("PASS: Stage 5 validation honors cancellation"); }
    }

    private static async Task CheckAdvisoryAsync(ApplicationDbContext db, List<Activity> activities, List<Activity> challenges)
    {
        const string prefix = "#include <iostream>\nint main(){int length=6,width=4,area=length*width;";
        const string valid = prefix + "std::cout<<area;}";
        const string compilationError = "int main(){";
        const string errorMarker = "advisory-exception-detail-must-stay-private";
        var stage1 = challenges[0].Id;
        var stage2 = challenges[1].Id;
        (string Name, int Activity, bool? Enabled, int? Mapping, string Source, CodingChallengeActionStatus Status,
            CodingChallengeAdvisoryVerdict? Verdict, string? Fault)[] cases =
        [
            ("missing section", stage2, null, null, valid, CodingChallengeActionStatus.Completed, null, null),
            ("disabled with mapping", stage2, false, stage2, valid, CodingChallengeActionStatus.Completed, null, null),
            ("enabled without mapping", stage2, true, null, valid, CodingChallengeActionStatus.Completed, null, null),
            ("unknown mapping", stage2, true, int.MaxValue, valid, CodingChallengeActionStatus.Completed, null, null),
            ("incorrect mapping to Stage 1", stage1, true, stage1, valid, CodingChallengeActionStatus.Completed, null, null),
            ("Stage 1 failure", stage1, true, stage2, valid, CodingChallengeActionStatus.Rejected, null, "output"),
            ("Stage 1 pass with Stage 2 enabled", stage1, true, stage2, valid, CodingChallengeActionStatus.Completed, null, null),
            ("Stage 2 accepted", stage2, true, stage2, valid, CodingChallengeActionStatus.Completed, CodingChallengeAdvisoryVerdict.Accepted, null),
            ("Stage 2 rejected", stage2, true, stage2, "#include <iostream>\nint main(){std::cout<<24;}", CodingChallengeActionStatus.Completed, CodingChallengeAdvisoryVerdict.Rejected, null),
            ("unused Stage 2 multiplication", stage2, true, stage2, prefix + "std::cout<<24;}", CodingChallengeActionStatus.Completed, CodingChallengeAdvisoryVerdict.Rejected, null),
            ("hardcoded Stage 2 operands", stage2, true, stage2, "#include <iostream>\nint main(){int length=6,width=4,x=6,y=4,area=x*y; std::cout<<area;}", CodingChallengeActionStatus.Completed, CodingChallengeAdvisoryVerdict.Rejected, null),
            ("Stage 2 inconclusive", stage2, true, stage2, prefix + "if(true) std::cout<<area;}", CodingChallengeActionStatus.Completed, CodingChallengeAdvisoryVerdict.Inconclusive, null),
            ("analyzer throws", stage2, true, stage2, valid, CodingChallengeActionStatus.Completed, CodingChallengeAdvisoryVerdict.Inconclusive, "analyzer"),
            ("analyzer cancellation without request cancellation", stage2, true, stage2, valid, CodingChallengeActionStatus.Completed, CodingChallengeAdvisoryVerdict.Inconclusive, "internal cancel"),
            ("request cancellation during analysis", stage2, true, stage2, valid, CodingChallengeActionStatus.Success, null, "request cancel"),
            ("diagnostic sink failure", stage2, true, stage2, valid, CodingChallengeActionStatus.Completed, CodingChallengeAdvisoryVerdict.Accepted, "logger"),
            ("compilation failure", stage2, true, stage2, compilationError, CodingChallengeActionStatus.Rejected, null, "compile"),
            ("incorrect output", stage2, true, stage2, valid, CodingChallengeActionStatus.Rejected, null, "output"),
            ("provider timeout", stage2, true, stage2, valid, CodingChallengeActionStatus.ProviderUnavailable, null, "timeout")
        ];
        var mandatoryCases = cases.Select(item =>
        {
            item.Status = item.Name switch
            {
                "missing section" or "enabled without mapping" or "unknown mapping"
                    => CodingChallengeActionStatus.NotConfigured,
                _ when item.Verdict == CodingChallengeAdvisoryVerdict.Rejected => CodingChallengeActionStatus.Rejected,
                "Stage 2 inconclusive" or "analyzer throws" or "analyzer cancellation without request cancellation"
                    => CodingChallengeActionStatus.StructuralInconclusive,
                _ => item.Status
            };
            if (item.Name == "disabled with mapping")
                item.Verdict = CodingChallengeAdvisoryVerdict.Accepted;
            return item;
        });
        var passed = 0;
        foreach (var (item, mandatory) in cases.Select(item => (item, false))
            .Concat(mandatoryCases.Select(item => (item, true))))
        {
            var user = await SeedAdvisoryStudentAsync(db, activities, item.Activity);
            using var cancellation = new CancellationTokenSource();
            var judgeCalls = 0;
            var judge = new AdvisoryJudge((_, input, _) =>
            {
                judgeCalls++;
                if (item.Fault == "timeout")
                    throw new OperationCanceledException("Simulated provider deadline.");
                if (item.Fault == "compile")
                    return Task.FromResult(new Judge0ExecutionResult(Judge0ExecutionStatus.CompilationError));
                return Task.FromResult(new Judge0ExecutionResult(Judge0ExecutionStatus.Accepted,
                    item.Fault == "output" && judgeCalls == 2 ? "wrong" : "out:" + input));
            });
            var analyzer = new AdvisorySpy((source, token) =>
            {
                if (item.Fault == "analyzer") throw new InvalidOperationException(errorMarker);
                if (item.Fault == "internal cancel") throw new OperationCanceledException(errorMarker);
                if (item.Fault == "request cancel") cancellation.Cancel();
                return new Stage2CodingChallengeAdvisoryValidator().Analyze(source, token);
            });
            analyzer.OnCall = () =>
            {
                analyzer.CalledBeforeCompletion = judgeCalls == 2 &&
                    !db.UserActivityProgresses.AsNoTracking().Any(row => row.UserId == user && row.ActivityId == item.Activity);
            };
            var logger = new AdvisoryLogger(item.Fault == "logger");
            using var host = CreateAdvisoryHost(db, judge, analyzer, logger,
                mandatory ? false : item.Enabled, item.Mapping, mandatory: mandatory);
            await host.StartAsync();
            await using var scope = host.Services.CreateAsyncScope();
            var service = scope.ServiceProvider.GetRequiredService<ICodingChallengeService>();
            var progress = scope.ServiceProvider.GetRequiredService<IStudentProgressService>();
            var before = await progress.GetProgressAsync(user);
            Check(before.TotalXp == (item.Activity == stage1 ? 45 : 145), item.Name + " prerequisite XP");
            var request = new EvaluateCodingChallengeRequest { SourceCode = item.Source };
            if (item.Fault == "request cancel")
            {
                await ThrowsAsync<OperationCanceledException>(() => service.EvaluateAsync(user, item.Activity, request, cancellation.Token));
                Check(analyzer.Calls == 1 && logger.Events.Count == 0 && judgeCalls == 2, "request cancellation propagates without advisory event");
            }
            else
            {
                var result = await service.EvaluateAsync(user, item.Activity, request, cancellation.Token);
                Check(result.Status == item.Status, item.Name + " preserves Judge0 result");
                if (item.Status is CodingChallengeActionStatus.Completed or CodingChallengeActionStatus.Rejected)
                {
                    var expected = item.Status.ToString();
                    Check(System.Text.Json.JsonSerializer.Serialize(result.Response, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))
                        == "{\"status\":\"" + expected + "\",\"completionStatus\":\"" + expected + "\"}", item.Name + " preserves response DTO");
                }
                else if (item.Status == CodingChallengeActionStatus.StructuralInconclusive)
                {
                    Check(result.Response is { Status: "StructuralInconclusive", CompletionStatus: null },
                        item.Name + " returns only the safe unresolved status");
                }
                else
                {
                    Check(result.Response == null, item.Name + " preserves provider error mapping");
                }
                Check(analyzer.Calls == (item.Verdict.HasValue ? 1 : 0), item.Name + " advisory call count");
                var expectedJudgeCalls = item.Status == CodingChallengeActionStatus.NotConfigured ? 0
                    : item.Fault is "compile" or "timeout" ? 1 : 2;
                Check(judgeCalls == expectedJudgeCalls, item.Name + " Judge0 call count");
                var category = item.Fault is "analyzer" or "internal cancel" ? "AnalyzerError" : "Analyzed";
                Check(item.Verdict is { } verdict
                    ? logger.Events.SequenceEqual([(verdict, category)])
                    : logger.Events.Count == 0, item.Name + " emits only verdict and category");
            }
            var completed = item.Status == CodingChallengeActionStatus.Completed;
            Check(analyzer.Calls == 0 || analyzer.CalledBeforeCompletion,
                item.Name + " advisory runs after Judge0 and before completion");
            Check(await db.UserActivityProgresses.CountAsync(row => row.UserId == user && row.ActivityId == item.Activity)
                  == (completed ? 1 : 0), item.Name + " completion row count");
            var after = await progress.GetProgressAsync(user);
            var stageOrder = item.Activity == stage1 ? 1 : 2;
            Check(after.TotalXp == before.TotalXp + (completed ? 25 : 0) &&
                after.Stages.Single(stage => stage.Order == stageOrder).Activities
                    .Single(activity => activity.Type == ActivityType.Quiz).IsUnlocked == completed,
                item.Name + " XP and Quiz unlock");
            if (completed)
            {
                var originalJudgeCalls = judgeCalls;
                var originalAnalysisCalls = analyzer.Calls;
                var replay = await service.EvaluateAsync(user, item.Activity, request, default);
                Check(replay.Status == CodingChallengeActionStatus.AlreadyCompleted && judgeCalls == originalJudgeCalls
                    && analyzer.Calls == originalAnalysisCalls && (await progress.GetProgressAsync(user)).TotalXp == after.TotalXp,
                    item.Name + " replay skips Judge0 and advisory and awards no XP");
            }
            passed++;
        }

        await CheckStage4MandatoryIntegrationAsync(db, activities, challenges[3].Id);
        await CheckStage5MandatoryIntegrationAsync(db, activities, challenges[4].Id);

        var concurrentUser = await SeedAdvisoryStudentAsync(db, activities, stage2);
        var bothStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var submissions = 0;
        var concurrentJudge = new AdvisoryJudge(async (_, input, token) =>
        {
            if (input == "one")
            {
                if (Interlocked.Increment(ref submissions) == 2) bothStarted.SetResult();
                await bothStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            }
            return new(Judge0ExecutionStatus.Accepted, "out:" + input);
        });
        var concurrentAnalyzer = new AdvisorySpy(new Stage2CodingChallengeAdvisoryValidator().Analyze);
        // Each evaluation has its own EF scope. A semaphore in the test serializes completion
        // to model overlapping evaluations without relying on SQLite's SQL Server error handling.
        using var completionGate = new SemaphoreSlim(1);
        using var concurrentHost = CreateAdvisoryHost(db, concurrentJudge, concurrentAnalyzer, new AdvisoryLogger(false),
            true, stage2, completionGate, mandatory: true);
        await concurrentHost.StartAsync();
        async Task<CodingChallengeActionStatus> EvaluateAsync()
        {
            await using var scope = concurrentHost.Services.CreateAsyncScope();
            return (await scope.ServiceProvider.GetRequiredService<ICodingChallengeService>()
                .EvaluateAsync(concurrentUser, stage2, new() { SourceCode = valid }, default)).Status;
        }
        var results = await Task.WhenAll(EvaluateAsync(), EvaluateAsync());
        Check(results.Contains(CodingChallengeActionStatus.Completed) && results.Contains(CodingChallengeActionStatus.AlreadyCompleted)
            && concurrentAnalyzer.Calls == 2 && submissions == 2
            && await db.UserActivityProgresses.CountAsync(row => row.UserId == concurrentUser && row.ActivityId == stage2) == 1
            && (await new StudentProgressService(new StageRepository(db), new UserActivityProgressRepository(db))
                .GetProgressAsync(concurrentUser)).TotalXp == 170, "overlapping evaluations preserve one completion and one 25 XP award");
        Console.WriteLine($"Stage 2 validation checks: {passed + 1} advisory and mandatory scenarios passed.");
    }

    private static async Task CheckStage4MandatoryIntegrationAsync(ApplicationDbContext db, List<Activity> activities, int stage4ActivityId)
    {
        const string valid = "#include <iostream>\nint main(){for(int i=0;i<5;i++){std::cout<<\"Gold\"<<std::endl;}return 0;}";
        const string hardcoded = "#include <iostream>\nint main(){std::cout<<\"Gold\"<<std::endl;std::cout<<\"Gold\"<<std::endl;std::cout<<\"Gold\"<<std::endl;std::cout<<\"Gold\"<<std::endl;std::cout<<\"Gold\"<<std::endl;return 0;}";
        var judge = new AdvisoryJudge((_, input, _) => Task.FromResult(new Judge0ExecutionResult(Judge0ExecutionStatus.Accepted, "out:" + input)));
        var analyzer = new AdvisorySpy(new Stage2CodingChallengeAdvisoryValidator().Analyze);

        var validUser = await SeedAdvisoryStudentAsync(db, activities, stage4ActivityId);
        using (var host = CreateAdvisoryHost(db, judge, analyzer, new AdvisoryLogger(false), false, 9,
            stage4Mandatory: true, stage4Mapping: stage4ActivityId))
        {
            await host.StartAsync();
            await using var scope = host.Services.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var progress = services.GetRequiredService<IStudentProgressService>();
            var before = await progress.GetProgressAsync(validUser);
            var result = await services.GetRequiredService<ICodingChallengeService>()
                .EvaluateAsync(validUser, stage4ActivityId, new() { SourceCode = valid }, default);
            var after = await progress.GetProgressAsync(validUser);
            Check(result.Status == CodingChallengeActionStatus.Completed && after.TotalXp == before.TotalXp + 25
                && analyzer.Calls == 0, "Stage 4 dedicated mandatory policy accepts structurally valid code and awards configured XP once");
        }

        var rejectedUser = await SeedAdvisoryStudentAsync(db, activities, stage4ActivityId);
        using (var host = CreateAdvisoryHost(db, judge, analyzer, new AdvisoryLogger(false), false, 9,
            stage4Mandatory: true, stage4Mapping: stage4ActivityId))
        {
            await host.StartAsync();
            await using var scope = host.Services.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var progress = services.GetRequiredService<IStudentProgressService>();
            var before = await progress.GetProgressAsync(rejectedUser);
            var result = await services.GetRequiredService<ICodingChallengeService>()
                .EvaluateAsync(rejectedUser, stage4ActivityId, new() { SourceCode = hardcoded }, default);
            var after = await progress.GetProgressAsync(rejectedUser);
            Check(result.Status == CodingChallengeActionStatus.Rejected && after.TotalXp == before.TotalXp
                && !await db.UserActivityProgresses.AnyAsync(row => row.UserId == rejectedUser && row.ActivityId == stage4ActivityId),
                "Stage 4 dedicated mandatory policy rejects output-only code without completion or XP");
        }
        Console.WriteLine("Stage 4 mandatory evaluation integration checks passed.");
    }

    private static async Task CheckStage5MandatoryIntegrationAsync(ApplicationDbContext db, List<Activity> activities, int stage5ActivityId)
    {
        Check(stage5ActivityId == 24, "Stage 5 mandatory policy targets catalog ActivityId 24");
        const string valid = "#include <iostream>\nint main(){int numbers[5]={5,10,15,20,25};std::cout<<numbers[2];return 0;}";
        const string hardcoded = "#include <iostream>\nint main(){int numbers[5]={5,10,15,20,25};std::cout<<15;return 0;}";
        var judge = new AdvisoryJudge((_, input, _) => Task.FromResult(new Judge0ExecutionResult(Judge0ExecutionStatus.Accepted, "out:" + input)));

        var disabledUser = await SeedAdvisoryStudentAsync(db, activities, stage5ActivityId);
        var disabledAnalyzer = new AdvisorySpy(new Stage2CodingChallengeAdvisoryValidator().Analyze);
        using (var host = CreateAdvisoryHost(db, judge, disabledAnalyzer, new AdvisoryLogger(false), false, 9,
            stage5Mandatory: false, stage5Mapping: stage5ActivityId))
        {
            await host.StartAsync();
            await using var scope = host.Services.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var before = await services.GetRequiredService<IStudentProgressService>().GetProgressAsync(disabledUser);
            var result = await services.GetRequiredService<ICodingChallengeService>()
                .EvaluateAsync(disabledUser, stage5ActivityId, new() { SourceCode = hardcoded }, default);
            var after = await services.GetRequiredService<IStudentProgressService>().GetProgressAsync(disabledUser);
            Check(result.Status == CodingChallengeActionStatus.Completed && after.TotalXp == before.TotalXp + 25
                && disabledAnalyzer.Calls == 0, "Stage 5 mandatory validation remains disabled unless its dedicated option is enabled");
        }

        var validUser = await SeedAdvisoryStudentAsync(db, activities, stage5ActivityId);
        var validAnalyzer = new AdvisorySpy(new Stage2CodingChallengeAdvisoryValidator().Analyze);
        using (var host = CreateAdvisoryHost(db, judge, validAnalyzer, new AdvisoryLogger(false), false, 9,
            stage5Mandatory: true, stage5Mapping: stage5ActivityId))
        {
            await host.StartAsync();
            await using var scope = host.Services.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var before = await services.GetRequiredService<IStudentProgressService>().GetProgressAsync(validUser);
            var result = await services.GetRequiredService<ICodingChallengeService>()
                .EvaluateAsync(validUser, stage5ActivityId, new() { SourceCode = valid }, default);
            var after = await services.GetRequiredService<IStudentProgressService>().GetProgressAsync(validUser);
            Check(result.Status == CodingChallengeActionStatus.Completed && after.TotalXp == before.TotalXp + 25
                && await db.UserActivityProgresses.CountAsync(row => row.UserId == validUser && row.ActivityId == stage5ActivityId) == 1,
                "Stage 5 mandatory validation accepts a connected array solution and awards XP once");
        }

        var rejectedUser = await SeedAdvisoryStudentAsync(db, activities, stage5ActivityId);
        var rejectedAnalyzer = new AdvisorySpy(new Stage2CodingChallengeAdvisoryValidator().Analyze);
        using (var host = CreateAdvisoryHost(db, judge, rejectedAnalyzer, new AdvisoryLogger(false), false, 9,
            stage5Mandatory: true, stage5Mapping: stage5ActivityId))
        {
            await host.StartAsync();
            await using var scope = host.Services.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var before = await services.GetRequiredService<IStudentProgressService>().GetProgressAsync(rejectedUser);
            var result = await services.GetRequiredService<ICodingChallengeService>()
                .EvaluateAsync(rejectedUser, stage5ActivityId, new() { SourceCode = hardcoded }, default);
            var after = await services.GetRequiredService<IStudentProgressService>().GetProgressAsync(rejectedUser);
            Check(result.Status == CodingChallengeActionStatus.Rejected && after.TotalXp == before.TotalXp
                && !await db.UserActivityProgresses.AnyAsync(row => row.UserId == rejectedUser && row.ActivityId == stage5ActivityId),
                "Stage 5 mandatory validation rejects hardcoded output without completion or XP");
        }
        Console.WriteLine("Stage 5 mandatory evaluation integration checks passed.");
    }

    private static async Task<string> SeedAdvisoryStudentAsync(ApplicationDbContext db, List<Activity> activities, int target)
    {
        var user = "advisory-" + Guid.NewGuid().ToString("N");
        db.Users.Add(new ApplicationUser { Id = user, UserName = user });
        db.UserActivityProgresses.AddRange(activities.TakeWhile(activity => activity.Id != target)
            .Select(activity => new UserActivityProgress { UserId = user, ActivityId = activity.Id }));
        await db.SaveChangesAsync();
        return user;
    }

    private static IHost CreateAdvisoryHost(ApplicationDbContext db, AdvisoryJudge judge, AdvisorySpy analyzer, AdvisoryLogger logger,
        bool? enabled, int? mapping, SemaphoreSlim? completionGate = null, bool mandatory = false,
        bool stage4Mandatory = false, int? stage4Mapping = null, bool stage5Mandatory = false, int? stage5Mapping = null)
    {
        var builder = new HostApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Services.AddLogging();
        builder.Services.AddDbContext<ApplicationDbContext>(options => options.UseSqlite(db.Database.GetConnectionString()));
        if (enabled.HasValue)
            builder.Configuration["CodingChallenges:AdvisoryValidation:Enabled"] = enabled.Value.ToString();
        if (mapping.HasValue)
            builder.Configuration["CodingChallenges:AdvisoryValidation:Stage2ActivityId"] = mapping.Value.ToString();
        else
            builder.Configuration["CodingChallenges:AdvisoryValidation:Stage2ActivityId"] = int.MinValue.ToString();
        if (mandatory)
            builder.Configuration["CodingChallenges:AdvisoryValidation:MandatoryEnabled"] = "true";
        builder.Configuration["CodingChallenges:AdvisoryValidation:Stage4MandatoryEnabled"] = stage4Mandatory.ToString();
        if (stage4Mapping.HasValue)
            builder.Configuration["CodingChallenges:AdvisoryValidation:Stage4ActivityId"] = stage4Mapping.Value.ToString();
        builder.Configuration["CodingChallenges:AdvisoryValidation:Stage5MandatoryEnabled"] = stage5Mandatory.ToString();
        if (stage5Mapping.HasValue)
            builder.Configuration["CodingChallenges:AdvisoryValidation:Stage5ActivityId"] = stage5Mapping.Value.ToString();
        builder.Configuration["EmailConfirmation:PublicBaseUrl"] = "https://example.invalid";
        builder.Configuration["EmailSettings:SmtpServer"] = "example.invalid";
        builder.Configuration["EmailSettings:Port"] = "587";
        builder.Configuration["EmailSettings:SenderEmail"] = "test@example.invalid";
        builder.Configuration["EmailSettings:SenderName"] = "Offline fixture";
        builder.Configuration["EmailSettings:AppPassword"] = "synthetic-test-value";
        builder.Services.AddRepositories();
        builder.Services.AddApplicationServices(builder.Configuration);
        builder.Services.AddCodingChallengeIntegrations(builder.Configuration);
        builder.Services.AddSingleton<IJudge0Client>(judge);
        builder.Services.AddSingleton<IGeminiHintClient, FakeGeminiClient>();
        builder.Services.AddSingleton<ILogger<CodingChallengeService>>(logger);
        if (completionGate != null)
            builder.Services.Replace(ServiceDescriptor.Scoped<IUserActivityProgressRepository>(services =>
                new SerializedProgressRepository(services.GetRequiredService<ApplicationDbContext>(), completionGate)));
        return CompleteAdvisoryRegistration(builder, analyzer);
    }

    private static IHost CompleteAdvisoryRegistration(HostApplicationBuilder builder, AdvisorySpy analyzer)
    {
        var registration = builder.Services.Single(service => service.ServiceType == typeof(ICodingChallengeAdvisoryValidator));
        Check(registration.Lifetime == ServiceLifetime.Singleton && registration.ImplementationType == typeof(Stage2CodingChallengeAdvisoryValidator),
            "application registers the stateless Stage 2 validator");
        builder.Services.Replace(ServiceDescriptor.Singleton<ICodingChallengeAdvisoryValidator>(analyzer));
        return builder.Build();
    }

    private sealed class SerializedProgressRepository(ApplicationDbContext context, SemaphoreSlim gate) :
        GenericRepository<UserActivityProgress>(context), IUserActivityProgressRepository
    {
        private readonly UserActivityProgressRepository _inner = new(context);
        public Task<bool> HasCompletedActivityAsync(string user, int activity, CancellationToken token = default) =>
            _inner.HasCompletedActivityAsync(user, activity, token);
        public Task<List<UserActivityProgress>> GetCompletedActivitiesAsync(string user, CancellationToken token = default) =>
            _inner.GetCompletedActivitiesAsync(user, token);
        public async Task<bool> TryCreateAsync(UserActivityProgress row, CancellationToken token = default)
        {
            await gate.WaitAsync(token);
            try
            {
                return !await HasCompletedActivityAsync(row.UserId, row.ActivityId, token) && await _inner.TryCreateAsync(row, token);
            }
            finally
            {
                gate.Release();
            }
        }
    }

    private sealed class AdvisoryJudge(Func<string, string?, CancellationToken, Task<Judge0ExecutionResult>> execute) : IJudge0Client
    {
        public Task<Judge0ExecutionResult> ExecuteAsync(string source, string? input, CancellationToken token) => execute(source, input, token);
    }

    private sealed class AdvisorySpy(Func<string, CancellationToken, CodingChallengeAdvisoryVerdict> analyze) : ICodingChallengeAdvisoryValidator
    {
        private int _calls;
        public int Calls => _calls;
        public Action? OnCall { get; set; }
        public bool CalledBeforeCompletion { get; set; }
        public CodingChallengeAdvisoryVerdict Analyze(string source, CancellationToken token)
        {
            Interlocked.Increment(ref _calls);
            OnCall?.Invoke();
            return analyze(source, token);
        }
    }

    private sealed class AdvisoryLogger(bool throws) : ILogger<CodingChallengeService>
    {
        public ConcurrentQueue<(CodingChallengeAdvisoryVerdict Verdict, string Category)> Events { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => level == LogLevel.Debug;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> format)
        {
            var fields = ((IEnumerable<KeyValuePair<string, object?>>)state!).ToDictionary(pair => pair.Key, pair => pair.Value);
            Check(level == LogLevel.Debug && exception == null && fields.Count == 3 && fields.ContainsKey("{OriginalFormat}"),
                "no source, request identity or exception details in advisory event");
            Events.Enqueue(((CodingChallengeAdvisoryVerdict)fields["Verdict"]!, (string)fields["Category"]!));
            if (throws) throw new InvalidOperationException("Simulated broken log sink.");
        }
    }
}
