using System.Text.Json;
using CodyPlus.BLL.Services.CodingBattle;
using CodyPlus.BLL.Services.CodingChallenges;

// Mocked providers only. No hosting, database or provider credentials.
internal static class CodingBattleDifficultyChecks
{
    private static int assertions;
    private static readonly BattleTemplateCatalog Catalog=BattleProviderData.Catalog;
    private static readonly BattleQuestionOptions Limits=BattleProviderData.Limits;
    private static readonly IReadOnlyDictionary<string,int> Levels=new Dictionary<string,int>
    {
        ["print-parts-v1"]=1,["print-lines-v1"]=1,["print-number-v1"]=1,["array-direct-v1"]=1,
        ["rectangle-v1"]=2,["copied-product-v1"]=2,["if-else-v1"]=2,["inverse-if-v1"]=2,["for-repeat-v1"]=2,["array-index-v1"]=2,
        ["reassigned-sum-v1"]=3,["branch-value-v1"]=3,["for-counter-v1"]=3,["for-after-v1"]=3,
        ["array-copy-v1"]=4,["for-accumulate-v1"]=4,["sequential-branches-v1"]=5,["array-branch-total-v1"]=5
    };
    private static void Check(bool condition,string message)
    {if(!condition)throw new InvalidOperationException("FAIL Battle difficulty: "+message);assertions++;Console.WriteLine("PASS Battle difficulty: "+message);}
    private static BattleQuestionCandidate Candidate(string id,Dictionary<string,object>? p=null)=>BattleProviderData.Candidate(Catalog.Templates.Single(t=>t.Id==id),p);
    private static bool Progressive(IReadOnlyList<BattlePreparedQuestion> questions)=>questions.Select((q,i)=>
        Levels[BattleProviderData.SourceTemplates[q.SourceCode]]==i+1).All(x=>x);
    private static string Set(BattlePreparedQuestion q)=>JsonSerializer.Serialize(q.Choices.Select(c=>BattleQuestionJson.Normalize(c.Text)).Order(StringComparer.Ordinal));
    private static BattleQuestionCandidate Unique(BattleTemplatePlan plan,int slot)
    {
        var q=Candidate(plan.TemplateId);var expected=BattleProviderData.Oracle(q.TemplateId,q.Parameters);
        return q with{Choices=new[]{expected,(1000+slot*10).ToString(),(1001+slot*10).ToString(),(1002+slot*10).ToString()}};
    }
    public static async Task RunAsync()
    {
        assertions=0;Profiles();Degeneracy();NewTemplateDomains();await Variety();await PartialBatches();await Collisions();await InvalidFallbackPreflight();await GenerationProfileContract();Representatives();
        Console.WriteLine($"Battle difficulty checks passed: {assertions} assertions. Database-free, mocked providers; no live verification claimed.");
    }
    private static void Profiles()
    {
        foreach(var template in Catalog.Templates)
        {
            var level=(BattleDifficulty)Levels[template.Id];
            Check(BattleDifficultyPolicy.Level(template.Id)==level,template.Id+" has the reviewed semantic level");
            foreach(var maximum in new[]{false,true})
            {
                var q=Candidate(template.Id,BattleProviderData.ProfileParameters(template,maximum));
                Check(BattleQuestionValidator.TryOffline(Catalog,Limits,q,out var rendered)&&BattleDifficultyPolicy.Matches(q,level)
                    &&rendered.ExpectedOutput==BattleProviderData.Oracle(q.TemplateId,q.Parameters),template.Id+" profile boundary independently calculated, maximum="+maximum);
                Check(Enum.GetValues<BattleDifficulty>().Where(d=>d!=level).All(d=>!BattleDifficultyPolicy.Matches(q,d)),template.Id+" cannot be relabelled into another tier");
                Check(rendered.SourceCode.Length<600&&rendered.SourceCode.Split('\n').Length<=30&&rendered.ExpectedOutput.Length<=40,
                    template.Id+" compact beginner tracing budget");
                Check(Readable(rendered.SourceCode),template.Id+" readable trusted C++ at profile boundary");
            }
        }
    }
    internal static bool Readable(string source)
    {
        if(!source.StartsWith("#include <iostream>\nusing namespace std;\n\nint main() {\n",StringComparison.Ordinal)
            ||source.Contains("std::",StringComparison.Ordinal)||source.Contains('\t'))return false;
        var depth=0;
        foreach(var line in source.Split('\n').Skip(3))
        {
            if(line.Length==0)continue;
            var text=line.TrimStart();
            if(text.StartsWith('}'))depth--;
            if(line.Length-text.Length!=depth*4)return false;
            if(text.EndsWith('{'))depth++;
            // Only for headers contain multiple statement separators; bodies must be expanded.
            if(!text.StartsWith("for (",StringComparison.Ordinal)&&text.Count(c=>c==';')>1)return false;
        }
        return depth==0;
    }
    private static void Degeneracy()
    {
        var cases=new (string Id,Action<Dictionary<string,object>> Change)[]
        {
            ("rectangle-v1",p=>p["width"]=1),("copied-product-v1",p=>p["a"]=1),
            ("reassigned-sum-v1",p=>p["delta"]=0),("reassigned-sum-v1",p=>p["b"]=0),
            ("for-repeat-v1",p=>p["count"]=1),("for-repeat-v1",p=>p["count"]=4),
            ("for-counter-v1",p=>p["count"]=2),("for-after-v1",p=>p["count"]=1),
            ("array-direct-v1",p=>{foreach(var key in new[]{"a","b","c","d","e"})p[key]=1;}),
            ("array-index-v1",p=>p["b"]=p["a"]),("array-copy-v1",p=>p["next"]=p["index"]),
            ("array-copy-v1",p=>p["b"]=p["a"]),
            ("array-branch-total-v1",p=>p["b"]=p["a"]),
            ("array-branch-total-v1",p=>{p["a"]=1;p["b"]=2;p["c"]=3;p["threshold"]=5;}),
            ("array-branch-total-v1",p=>{p["a"]=3;p["b"]=4;p["c"]=5;p["threshold"]=2;})
        };
        foreach(var test in cases)
        {
            var t=Catalog.Templates.Single(t=>t.Id==test.Id);var p=BattleProviderData.ProfileParameters(t);test.Change(p);var q=Candidate(t.Id,p);
            Check(Catalog.TryRender(q,Limits,out _)&&!BattleQuestionValidator.TryOffline(Catalog,Limits,q,out _)
                &&BattleQuestionValidator.RejectionReason(Catalog,Limits,q)=="DIFFICULTY_PROFILE",test.Id+" safety-valid but degenerate parameters are rejected");
        }
    }
    private static void NewTemplateDomains()
    {
        var accepted=0;var rejected=0;
        void Verify(BattleQuestionCandidate q,bool expected)
        {
            var valid=BattleQuestionValidator.TryOffline(Catalog,Limits,q,out var rendered);
            if(valid!=expected||valid&&rendered.ExpectedOutput!=BattleProviderData.Oracle(q.TemplateId,q.Parameters))throw new InvalidOperationException("New template domain or independent output mismatch: "+q.TemplateId);
            if(valid)accepted++;else rejected++;
        }
        for(var start=1;start<=3;start++)for(var count=3;count<=4;count++)for(var initial=1;initial<=5;initial++)
            Verify(Candidate("for-accumulate-v1",new(){["start"]=start,["count"]=count,["initial"]=initial}),true);
        Check(accepted==30&&rejected==0,"all30 accumulation parameter combinations preserve independent sum semantics");
        accepted=0;
        for(var seed=1;seed<=6;seed++)for(var initial=1;initial<=5;initial++)for(var step=1;step<=3;step++)for(var threshold=2;threshold<=7;threshold++)
            Verify(Candidate("sequential-branches-v1",new(){["seed"]=seed,["initial"]=initial,["step"]=step,["threshold"]=threshold}),true);
        Check(accepted==540,"all540 sequential-branch combinations use the changed state");
        accepted=0;
        for(var a=1;a<=6;a++)for(var b=1;b<=6;b++)for(var c=1;c<=6;c++)for(var threshold=2;threshold<=5;threshold++)for(var initial=1;initial<=3;initial++)
        {
            var valid=a!=b&&b!=c&&a!=c&&Math.Min(a,Math.Min(b,c))<threshold&&Math.Max(a,Math.Max(b,c))>=threshold;
            Verify(Candidate("array-branch-total-v1",new(){["a"]=a,["b"]=b,["c"]=c,["threshold"]=threshold,["initial"]=initial}),valid);
        }
        Check(accepted>0&&rejected>0&&accepted+rejected==2592,"all2592 conditional-array combinations enforce distinct values and both branch outcomes");
    }
    private static async Task Variety()
    {
        var topics=Enumerable.Range(0,5).Select(_=>new HashSet<string>()).ToArray();var sequences=new HashSet<string>();
        for(var seed=0;seed<128;seed++)
        {
            var absent=new BattleFakeGenerator((_,_)=>throw new BattleQuestionUnavailableException());
            var service=BattleProviderData.Service(absent,new(),new BattleSeedRandom(seed));
            for(var count=1;count<=5;count++)
            {
                var plans=service.SelectPlans(count);
                Check(plans.Select(p=>Levels[p.TemplateId]).SequenceEqual(Enumerable.Range(1,count))&&plans.All(p=>Levels[p.TemplateId]==(int)p.Difficulty!.Value),"seed"+seed+" count"+count+" first-N plans");
                var fallback=await service.PrepareFallbackAsync(new(Guid.NewGuid(),count),CancellationToken.None);
                Check(Progressive(fallback)&&fallback.Select(Set).Distinct().Count()==count&&fallback.Select(q=>q.SourceCode).Distinct().Count()==count,"seed"+seed+" count"+count+" complete deduplicated fallback prefix");
                if(count==5)
                {
                    sequences.Add(string.Join(",",plans.Select(p=>p.TemplateId)));
                    for(var i=0;i<5;i++)topics[i].Add(plans[i].Concept);
                    Check(plans.Select(p=>p.Concept).Distinct().Count()>=3,"seed"+seed+" preferred concept diversity");
                }
            }
            Check(absent.Calls==0,"fallback-only preparation spends no Gemini quota");
        }
        Check(topics.All(t=>t.Count>=2)&&sequences.Count>=16,"every round varies concepts across seeds; no fixed curriculum-to-round mapping");
    }
    private static async Task PartialBatches()
    {
        for(var mask=0;mask<32;mask++)
        {
            var candidates=Array.Empty<BattleQuestionCandidate>();var codes=Array.Empty<string>();
            var generator=new BattleFakeGenerator((plans,_)=>
            {
                candidates=plans.Select(Unique).ToArray();codes=candidates.Select(q=>{Catalog.TryRender(q,Limits,out var r);return r.SourceCode;}).ToArray();
                return Task.FromResult<IReadOnlyList<BattleQuestionCandidate>>(candidates.Reverse().ToArray());
            });
            var judge=new BattleTestJudge{Run=(source,_)=>
            {
                var i=Array.IndexOf(codes,source);
                return Task.FromResult((mask&(1<<i))!=0?new Judge0ExecutionResult(Judge0ExecutionStatus.Accepted,BattleProviderData.Oracle(candidates[i].TemplateId,candidates[i].Parameters))
                    :new Judge0ExecutionResult(Judge0ExecutionStatus.RuntimeError));
            }};
            var result=await BattleProviderData.Service(generator,judge,new BattleSeedRandom(100+mask)).PrepareAsync(new(Guid.NewGuid(),5),CancellationToken.None);
            Check(Progressive(result)&&result.Count==5,"partial mask"+mask+" preserves all five original slots");
            Check(Enumerable.Range(0,5).All(i=>((mask&(1<<i))!=0)==(result[i].SourceCode==codes[i])),"partial mask"+mask+" retains verified AI and substitutes only failed slots");
            Check(result.Select(Set).Distinct().Count()==5&&result.Select(q=>q.SourceCode).Distinct().Count()==5,"partial mask"+mask+" final choices and code deduplicated");
            Check(generator.Calls==1&&judge.Calls==5&&judge.Peak<=2,"partial mask"+mask+" unchanged batch/submission/concurrency budgets");
        }
    }
    private static async Task Collisions()
    {
        var outputs=new Dictionary<string,string>();string[] ai=[];
        var generator=new BattleFakeGenerator((plans,_)=>
        {
            var list=plans.Select(Unique).ToArray();
            var one=BattleProviderData.Oracle(list[0].TemplateId,list[0].Parameters);var two=BattleProviderData.Oracle(list[1].TemplateId,list[1].Parameters);
            string[] same=one==two?[one,"collision-a","collision-b","collision-c"]:[one,two,"collision-a","collision-b"];
            list[0]=list[0] with{Choices=same};list[1]=list[1] with{Choices=same};
            ai=list.Select(q=>{Catalog.TryRender(q,Limits,out var r);outputs[r.SourceCode]=BattleProviderData.Oracle(q.TemplateId,q.Parameters);return r.SourceCode;}).ToArray();
            return Task.FromResult<IReadOnlyList<BattleQuestionCandidate>>(list);
        });
        var judge=new BattleTestJudge{Run=(code,_)=>Task.FromResult(new Judge0ExecutionResult(Judge0ExecutionStatus.Accepted,outputs[code]))};
        var result=await BattleProviderData.Service(generator,judge).PrepareAsync(new(Guid.NewGuid(),5),CancellationToken.None);
        Check(Progressive(result)&&result.Select(Set).Distinct().Count()==5&&!(result[0].SourceCode==ai[0]&&result[1].SourceCode==ai[1]),"verified cross-slot choice collision replaces an AI question without moving difficulty");
        var invalid=new BattleFakeGenerator((plans,_)=>
        {
            // A safe but degenerate Medium counter cannot be relabelled using its list position.
            var valid=plans.Select(Unique).ToList();var slot=plans.ToList().FindIndex(p=>p.Difficulty==BattleDifficulty.Medium);
            valid.RemoveAt(slot);
            var p=BattleProviderData.ProfileParameters(Catalog.Templates.Single(t=>t.Id=="for-counter-v1"));p["count"]=1;
            valid.Insert(0,Candidate("for-counter-v1",p));
            foreach(var q in valid){Catalog.TryRender(q,Limits,out var r);outputs[r.SourceCode]=BattleProviderData.Oracle(q.TemplateId,q.Parameters);}
            return Task.FromResult<IReadOnlyList<BattleQuestionCandidate>>(valid);
        });
        judge.Calls=0;
        var corrected=await BattleProviderData.Service(invalid,judge).PrepareAsync(new(Guid.NewGuid(),5),CancellationToken.None);
        Check(Progressive(corrected)&&judge.Calls==4,"wrong-profile candidate rejected before Judge0; subsequent slots do not shift");
    }
    private static async Task InvalidFallbackPreflight()
    {
        string[] ids=["print-parts-v1","print-lines-v1","print-number-v1","rectangle-v1","copied-product-v1","reassigned-sum-v1","branch-value-v1","for-counter-v1","for-after-v1","array-copy-v1","for-accumulate-v1","sequential-branches-v1","array-branch-total-v1"];
        var list=ids.Select(id=>Candidate(id)).ToArray();
        var collision=list.Take(3).Select(q=>BattleProviderData.Oracle(q.TemplateId,q.Parameters)).Append("4").ToArray();
        for(var i=0;i<5;i++)list[i]=list[i] with{Choices=collision};
        var json=JsonSerializer.Serialize(new{version=1,liveJudge0Verified=true,questions=list.Select(q=>new
        {candidate=new{templateId=q.TemplateId,parameters=q.Parameters,prompt=q.Prompt,choices=q.Choices,proposedCorrectIndex=q.Choices.ToList().IndexOf(BattleProviderData.Oracle(q.TemplateId,q.Parameters))},expectedOutput=BattleProviderData.Oracle(q.TemplateId,q.Parameters)})});
        var bank=new BattleFallbackBank(Catalog,Limits,json,false);
        Check(bank.IsValid,"synthetic individually valid bank has required level/family coverage");
        var generator=new BattleFakeGenerator((_,_)=>throw new InvalidOperationException("Provider must not be reached."));var judge=new BattleTestJudge();var rejected=false;
        try{await BattleProviderData.Service(generator,judge,bank:bank).PrepareAsync(new(Guid.NewGuid(),5),CancellationToken.None);}catch(BattleQuestionUnavailableException){rejected=true;}
        Check(rejected&&generator.Calls==0&&judge.Calls==0,"no valid cross-level deduplicated fallback sequence fails before any provider work");
    }
    private static async Task GenerationProfileContract()
    {
        var q=Candidate("rectangle-v1");
        var handler=new BattleProviderHttp(async(request,token)=>
        {
            using var body=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            using var text=JsonDocument.Parse(body.RootElement.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString()!);
            Check(text.RootElement.GetProperty("programContracts")[0].GetProperty("complexityConstraints").GetString()!.Contains("at least 2"),"prompt supplies precise semantic profile constraints");
            var parameters=body.RootElement.GetProperty("generationConfig").GetProperty("responseJsonSchema").GetProperty("properties").GetProperty("questions").GetProperty("items").GetProperty("anyOf")[0].GetProperty("properties").GetProperty("parameters").GetProperty("properties");
            Check(parameters.GetProperty("length").GetProperty("minimum").GetInt32()==2,"generation schema narrows profile bounds without widening integer parsing");
            return BattleProviderData.Envelope(BattleProviderData.Batch([q]));
        });
        var results=await BattleProviderData.Gemini(handler).GenerateAsync([new("VariablesArithmetic","rectangle-v1",BattleDifficulty.Easy)],CancellationToken.None);
        Check(results.Count==1&&handler.Calls==1,"profile-aware generation remains one mocked request and four-field candidates");
    }
    private static void Representatives()
    {
        var bank=BattleProviderData.FallbackBank();
        foreach(var id in new[]{"array-direct-v1","if-else-v1","reassigned-sum-v1","for-accumulate-v1","array-branch-total-v1"})
        {
            var q=bank.Questions.Single(q=>q.Rendered.TemplateId==id);
            Console.WriteLine("DIFFICULTY_REPRESENTATIVE "+JsonSerializer.Serialize(new{difficulty=(BattleDifficulty)Levels[id],templateId=id,
                sourceCode=q.Rendered.SourceCode,choices=q.Choices,expectedOutput=q.Rendered.ExpectedOutput,explanation=q.Rendered.Explanation}));
        }
    }
}
