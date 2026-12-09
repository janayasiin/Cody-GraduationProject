using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CodyPlus.BLL.Services.CodingBattle;
using CodyPlus.BLL.Services.CodingChallenges;
using CodyPlus.PL.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Collections.Concurrent;

internal static class CodingBattleProviderChecks
{
    private static int assertions;
    private static void Check(bool value,string name)
    {if(!value)throw new InvalidOperationException("FAIL Battle Providers: "+name);assertions++;Console.WriteLine("PASS Battle Providers: "+name);}
    private static readonly BattleTemplateCatalog Catalog=BattleProviderData.Catalog;
    private static readonly BattleQuestionOptions Settings=BattleProviderData.Limits;
    // Explicit database-free entry point: no Hub fixtures, hosting or real provider transports.
    public static async Task RunQuestionChecksAsync()
    {
        assertions=0;Templates();await GenerationContractsAndDiagnostics();FallbackAndShuffle();await Gemini();await Judge();
        await BackendAnswerDerivation();await LimitsAndCancellation();await Preparation();await CodingBattleDifficultyChecks.RunAsync();
        Console.WriteLine($"Battle question offline checks passed: {assertions} assertions. Mocked providers only; no application startup or database.");
    }
    private static async Task BackendAnswerDerivation()
    {
        var template=Catalog.Templates.Single(t=>t.Id=="array-index-v1");
        var parameters=BattleProviderData.Parameters(template);
        parameters["a"]=1;parameters["b"]=3;parameters["c"]=5;parameters["d"]=7;parameters["e"]=9;parameters["base"]=1;
        var original=BattleProviderData.Candidate(template,parameters);
        var expected=BattleProviderData.Oracle(template.Id,original.Parameters);
        var judge=new BattleTestJudge{Run=(source,_)=>
        {
            Check(Catalog.TryRender(original,Settings,out var rendered)&&source==rendered.SourceCode,
                "Judge receives only the trusted server-rendered program");
            return Task.FromResult(new Judge0ExecutionResult(Judge0ExecutionStatus.Accepted,expected));
        }};
        using var limits=new BattleProviderLimits(Settings);
        var validator=new BattleQuestionValidator(Catalog,Settings,judge,Options.Create(new Judge0Options()),limits);
        for(var position=0;position<4;position++)
        {
            var choices=new List<string>{"101","102","103"};choices.Insert(position,expected+" \r\n");
            var candidate=original with{Choices=choices};
            using var json=JsonDocument.Parse(JsonSerializer.Serialize(BattleProviderData.Private(candidate)));
            Check(BattleQuestionJson.TryCandidate(json.RootElement,out var parsed),"index-free candidate parses at answer position "+position);
            var verified=await validator.ValidateAsync(parsed,CancellationToken.None);
            Check(verified is not null&&verified.CorrectIndex==position,"backend derives normalized correct index "+position);
            var frozen=BattleQuestionValidator.Freeze(verified!,new BattleSeedRandom(10+position));
            Check(BattleQuestionJson.Normalize(frozen.Choices.Single(c=>c.ChoiceId==frozen.CorrectChoiceId).Text)==expected,
                "derived answer survives server-side shuffle at position "+position);
            Check(!JsonSerializer.Serialize(frozen.Choices).Contains("Correct",StringComparison.OrdinalIgnoreCase),
                "public choices do not disclose correctness");
        }
        judge.Run=(_,_)=>Task.FromResult(new Judge0ExecutionResult(Judge0ExecutionStatus.Accepted,"incorrect"));
        Check(await validator.ValidateAsync(original,CancellationToken.None) is null,"matching local choice cannot bypass independent Judge output verification");
        var invalid=JsonSerializer.SerializeToElement(new{templateId=original.TemplateId,parameters=original.Parameters,prompt=original.Prompt,
            choices=original.Choices,proposedCorrectIndex=0});
        Check(!BattleQuestionJson.TryCandidate(invalid,out _),"model-provided answer index is forbidden as an extra field");
    }
    public static async Task RunAsync()
    {
        assertions=0;Templates();await GenerationContractsAndDiagnostics();FallbackAndShuffle();await Gemini();await Judge();await BackendAnswerDerivation();await LimitsAndCancellation();await Preparation();await CodingBattleDifficultyChecks.RunAsync();
        await RealTransport();await ReserveFallback();await PreparationIsolationAndDeadline();
        Console.WriteLine($"Battle provider offline checks passed: {assertions} assertions. Reviewed templates, fake HTTP/Judge0 and loopback; no live providers.");
    }
    private static async Task GenerationContractsAndDiagnostics()
    {
        // Independently reviewed distinguishing semantics, not merely template identifiers.
        var semantics=new Dictionary<string,string>
        {
            ["print-parts-v1"]="exactly one ASCII space",["print-lines-v1"]="No final newline",
            ["print-number-v1"]="number in decimal",["rectangle-v1"]="length * width",
            ["copied-product-v1"]="copy by b",["reassigned-sum-v1"]="a+delta+b",
            ["if-else-v1"]="points >= threshold",["inverse-if-v1"]="points < threshold print Bronze",
            ["branch-value-v1"]="reward=low",["for-repeat-v1"]="including the final iteration",
            ["for-counter-v1"]="space after every value",["for-after-v1"]="start+count",
            ["array-direct-v1"]="zero-based",["array-index-v1"]="values[i+1], not values[i]",
            ["array-copy-v1"]="saved copy",["for-accumulate-v1"]="add i to total",
            ["sequential-branches-v1"]="changed x",["array-branch-total-v1"]="For i=0,1,2"
        };
        foreach(var template in Catalog.Templates)
        {
            var q=BattleProviderData.Candidate(template);
            Check(BattleQuestionValidator.RejectionReason(Catalog,Settings,q)=="ACCEPTED"
                &&BattleQuestionValidator.TryOffline(Catalog,Settings,q,out _),template.Id+" diagnostics preserve valid acceptance");
            var handler=new BattleProviderHttp(async(request,ct)=>
            {
                using var payload=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                var root=payload.RootElement;
                using var content=JsonDocument.Parse(root.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString()!);
                var contract=content.RootElement.GetProperty("programContracts")[0];
                Check(contract.GetProperty("templateId").GetString()==template.Id
                    &&contract.GetProperty("semantics").GetString()!.Contains(semantics[template.Id],StringComparison.Ordinal),
                    template.Id+" outgoing prompt includes reviewed execution semantics");
                var instruction=root.GetProperty("systemInstruction").GetProperty("parts")[0].GetProperty("text").GetString()!;
                Check(instruction.Contains("JSON integer literals")&&instruction.Contains("never decimal or exponent")
                    &&instruction.Contains("All four normalized choices must be distinct")&&instruction.Contains("exactly once")
                    &&instruction.Contains("UTF-16")&&instruction.Contains("leading/internal whitespace and case remain significant"),
                    template.Id+" prompt defines lexical integers, normalization, uniqueness and key requirements");
                var properties=root.GetProperty("generationConfig").GetProperty("responseJsonSchema").GetProperty("properties")
                    .GetProperty("questions").GetProperty("items").GetProperty("anyOf")[0].GetProperty("properties");
                Check(!properties.TryGetProperty("proposedCorrectIndex",out _)&&properties.EnumerateObject().Count()==4
                    &&instruction.Contains("Do not determine, propose, verify or return any correct answer index"),
                    template.Id+" Gemini is never asked for an answer index");
                Check(properties.GetProperty("prompt").GetProperty("enum")[0].GetString()==BattleTemplateCatalog.Prompt
                    &&properties.GetProperty("choices").GetProperty("items").GetProperty("minLength").GetInt32()==1,
                    template.Id+" supported schema excludes empty choices and requests reviewed prompt");
                foreach(var (name,spec) in template.Parameters)
                {
                    var parameter=properties.GetProperty("parameters").GetProperty("properties").GetProperty(name);
                    Check(spec.Values is null
                        ? parameter.GetProperty("type").GetString()=="integer"&&parameter.GetProperty("minimum").GetInt32()==spec.Minimum
                            &&parameter.GetProperty("maximum").GetInt32()==spec.Maximum
                        : parameter.GetProperty("enum").EnumerateArray().Select(v=>v.GetString()).SequenceEqual(spec.Values),
                        template.Id+" schema parameter matches renderer: "+name);
                }
                return BattleProviderData.Envelope(BattleProviderData.Batch([q]));
            });
            Check((await BattleProviderData.Gemini(handler).GenerateAsync([new(template.Concept,template.Id)],CancellationToken.None)).Count==1
                &&handler.Calls==1,template.Id+" mocked generation preserves candidate");
        }
        var baseline=BattleProviderData.Candidate(Catalog.Templates.Single(t=>t.Id=="print-number-v1"));
        void Reject(BattleQuestionCandidate q,string reason)
        {
            Check(BattleQuestionValidator.RejectionReason(Catalog,Settings,q)==reason
                &&!BattleQuestionValidator.TryOffline(Catalog,Settings,q,out _),"sanitized rejection: "+reason);
        }
        Reject(baseline with{Prompt=""},"PROMPT_EMPTY");
        Reject(baseline with{Choices=new[]{baseline.Choices[0],baseline.Choices[0]+" \r\n","x","y"}},"CHOICE_NORMALIZED_DUPLICATE");
        Reject(baseline with{Choices=new[]{"private-sentinel","x","y","z"}},"EXPECTED_OUTPUT_NOT_IN_CHOICES");
        Reject(baseline with{Parameters=JsonSerializer.SerializeToElement(new{label="Cody"})},"PARAMETER_KEYS");
        Reject(baseline with{Parameters=JsonSerializer.SerializeToElement(new{label="not-approved",number=7})},"PARAMETER_ENUM");
        Reject(baseline with{Parameters=JsonSerializer.SerializeToElement(new{label="Cody",number=21})},"PARAMETER_RANGE");
        foreach(var number in new[]{"7.0","7e0","\"7\"","true"})
        {
            using var json=JsonDocument.Parse("{\"label\":\"Cody\",\"number\":"+number+"}");
            Reject(baseline with{Parameters=json.RootElement.Clone()},number is "7.0" or "7e0"?"PARAMETER_INTEGER_LITERAL":"PARAMETER_TYPE");
        }
        var plans=Catalog.Templates.Where(t=>t.Concept=="Printing").Select(t=>new BattleTemplatePlan(t.Concept,t.Id)).ToArray();
        var duplicates=new BattleProviderHttp((_,_)=>Task.FromResult(BattleProviderData.Envelope(BattleProviderData.Batch(Enumerable.Repeat(baseline,3)))));
        var batch=await BattleProviderData.Gemini(duplicates).GenerateAsync(plans,CancellationToken.None);
        Check(batch.Count==3&&batch.Select(c=>c.TemplateId).Distinct().Count()==1,
            "duplicate families remain untrusted data; existing preparation deduplication/fallback policy is unchanged");
    }
    private static void Templates()
    {
        Check(Catalog.IsValid&&Catalog.Templates.Count==18,"embedded curriculum has eighteen reviewed families");
        foreach(var concept in BattleTemplateCatalog.Concepts)Check(Catalog.Templates.Count(t=>t.Concept==concept)>=3,"at least three semantic families: "+concept);
        foreach(var template in Catalog.Templates)
        {
            foreach(var maximum in new[]{false,true})
            {
                var candidate=BattleProviderData.Candidate(template,BattleProviderData.Parameters(template,maximum));
                Check(Catalog.TryRender(candidate,Settings,out var rendered)&&rendered.ExpectedOutput==BattleProviderData.Oracle(template.Id,candidate.Parameters),
                    template.Id+" independently derived boundary output, maximum="+maximum);
                Check(rendered.SourceCode.StartsWith("#include <iostream>")&&rendered.SourceCode.Contains("int main()")&&!rendered.SourceCode.Contains("cin")
                    &&rendered.SourceCode.Length<=2000,template.Id+" complete bounded program");
            }
            foreach(var parameter in template.Parameters)
            {
                var bad=BattleProviderData.Parameters(template);
                bad[parameter.Key]=parameter.Value.Values is null?(object)(parameter.Value.Minimum-1):"\"; system(\"unsafe\");";
                var baseline=BattleProviderData.Candidate(template);
                Check(!Catalog.TryRender(baseline with{Parameters=JsonSerializer.SerializeToElement(bad)},Settings,out _),template.Id+" rejects unsafe lower/string parameter "+parameter.Key);
                bad[parameter.Key]=parameter.Value.Values is null?(object)(parameter.Value.Maximum+1):17;
                Check(!Catalog.TryRender(baseline with{Parameters=JsonSerializer.SerializeToElement(bad)},Settings,out _),template.Id+" rejects upper/type parameter "+parameter.Key);
                bad[parameter.Key]=false;
                Check(!Catalog.TryRender(baseline with{Parameters=JsonSerializer.SerializeToElement(bad)},Settings,out _),template.Id+" rejects boolean parameter "+parameter.Key);
            }
            var extra=BattleProviderData.Parameters(template);extra["sourceCode"]="arbitrary model code";
            Check(!Catalog.TryRender(BattleProviderData.Candidate(template) with{Parameters=JsonSerializer.SerializeToElement(extra)},Settings,out _),
                template.Id+" parameters are a closed object");
        }
        foreach(var id in new[]{"if-else-v1","inverse-if-v1","branch-value-v1"})
            foreach(var points in new[]{49,50,51})
            {
                var t=Catalog.Templates.Single(t=>t.Id==id);var p=BattleProviderData.Parameters(t);p["points"]=points;p["threshold"]=50;
                var q=BattleProviderData.Candidate(t,p);
                Check(Catalog.TryRender(q,Settings,out var r)&&r.ExpectedOutput==BattleProviderData.Oracle(id,q.Parameters),id+" branch boundary "+points);
            }
        var reference=BattleProviderData.Candidate(Catalog.Templates[0]);
        Check(!Catalog.TryRender(reference with{TemplateId="pointers-v1"},Settings,out _),"unsupported concepts/templates rejected");
        Check(!new BattleTemplateCatalog("{}").IsValid,"malformed curriculum fails closed");
        var inverse=Catalog.TryRender(BattleProviderData.Candidate(Catalog.Templates.Single(t=>t.Id=="inverse-if-v1")),Settings,out var inv);
        Check(inverse&&inv.SourceCode.Contains("points < threshold")&&inv.SourceCode.Contains("else"),"inverse family has exchanged branches, not renamed constants");
        foreach(var family in new[]{"copied-product-v1","reassigned-sum-v1","for-after-v1","array-copy-v1"})
            Check(Catalog.TryRender(BattleProviderData.Candidate(Catalog.Templates.Single(t=>t.Id==family)),Settings,out _),family+" distinct data-flow family supported");
        var culture=System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            var customized=(System.Globalization.CultureInfo)System.Globalization.CultureInfo.InvariantCulture.Clone();customized.NumberFormat.NegativeSign="~";
            System.Globalization.CultureInfo.CurrentCulture=customized;
            var template=Catalog.Templates.Single(t=>t.Id=="reassigned-sum-v1");
            var candidate=BattleProviderData.Candidate(template) with{Choices=new[]{"-25","1","2","3"}};
            Check(Catalog.TryRender(candidate,Settings,out var result)&&result.SourceCode.Contains("x = -10")&&result.ExpectedOutput=="-25"&&!result.SourceCode.Contains('~'),
                "server locale cannot change C++ numeric literals or expected output");
        }
        finally{System.Globalization.CultureInfo.CurrentCulture=culture;}
    }
    private static void FallbackAndShuffle()
    {
        var bank=BattleProviderData.FallbackBank();Check(bank.IsValid&&bank.Questions.Count==13,"thirteen integrity-checked fallback entries with approved live verification evidence");
        foreach(var concept in BattleTemplateCatalog.Concepts)Check(bank.Questions.Where(q=>q.Rendered.Concept==concept).Select(q=>q.Rendered.TemplateId).Distinct().Count()>=2,"fallback semantic coverage: "+concept);
        using var doc=JsonDocument.Parse(BattleTemplateCatalog.ReadResource("fallback-questions.json"));
        var originalTen=string.Join("\n",doc.RootElement.GetProperty("questions").EnumerateArray().Take(10).Select(q=>q.GetRawText().Replace("\r\n","\n",StringComparison.Ordinal)));
        Check(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(originalTen)))=="745952790BD7773621E5B733895DE2C765F22E28C6385B1DBFD3A7DAED87AE96",
            "all ten original fallback objects preserve their reviewed fields, choices, outputs and historical indices");
        Check(doc.RootElement.GetProperty("liveJudge0Verified").GetBoolean()&&new BattleFallbackBank(Catalog,Settings).IsValid,"expanded bank metadata accurately records all thirteen verified questions");
        foreach(var entry in doc.RootElement.GetProperty("questions").EnumerateArray())
        {
            var legacy=entry.GetProperty("candidate");
            var q=new BattleQuestionCandidate(legacy.GetProperty("templateId").GetString()!,legacy.GetProperty("parameters"),
                legacy.GetProperty("prompt").GetString()!,legacy.GetProperty("choices").EnumerateArray().Select(c=>c.GetString()!).ToArray());
            Check(entry.GetProperty("expectedOutput").GetString()==BattleProviderData.Oracle(q.TemplateId,q.Parameters),
                "fallback output independently verified: "+q.TemplateId);
            Check(Catalog.TryRender(q,Settings,out var readable)&&CodingBattleDifficultyChecks.Readable(readable.SourceCode),
                "fallback uses the readable trusted renderer: "+q.TemplateId);
        }
        var text=BattleTemplateCatalog.ReadResource("fallback-questions.json");
        var unverified=System.Text.Json.Nodes.JsonNode.Parse(text)!;unverified["liveJudge0Verified"]=false;
        Check(!new BattleFallbackBank(Catalog,Settings,unverified.ToJsonString(),false).IsValid,
            "unverified fallback metadata fails closed even when checksum checking is disabled for a test");
        Check(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text.Replace("\r\n","\n",StringComparison.Ordinal).Replace("\n","\r\n",StringComparison.Ordinal).Replace("\r\n","\n",StringComparison.Ordinal))))==BattleFallbackBank.IntegrityHash,
            "reviewed resource integrity survives Git CRLF checkout without weakening content checks");
        Check(!new BattleFallbackBank(Catalog,Settings,text+" ",true).IsValid,"fallback integrity mismatch rejected");
        var simulated=System.Text.Json.Nodes.JsonNode.Parse(text)!;simulated["liveJudge0Verified"]=true;text=simulated.ToJsonString();
        var node=System.Text.Json.Nodes.JsonNode.Parse(text)!;node["questions"]!.AsArray().RemoveAt(0);
        Check(!new BattleFallbackBank(Catalog,Settings,node.ToJsonString(),false).IsValid,"insufficient bank rejected");
        node=System.Text.Json.Nodes.JsonNode.Parse(text)!;node["questions"]![0]!["expectedOutput"]="wrong";
        Check(!new BattleFallbackBank(Catalog,Settings,node.ToJsonString(),false).IsValid,"wrong bank answer rejected without relying on checksum");
        node=System.Text.Json.Nodes.JsonNode.Parse(text)!;node["questions"]![0]!["candidate"]!["proposedCorrectIndex"]=1;
        Check(!new BattleFallbackBank(Catalog,Settings,node.ToJsonString(),false).IsValid,"legacy fallback metadata must agree with backend-derived answer");
        node=System.Text.Json.Nodes.JsonNode.Parse(text)!;node["questions"]![0]!["candidate"]!["choices"]![1]="Cody Plus ";
        Check(!new BattleFallbackBank(Catalog,Settings,node.ToJsonString(),false).IsValid,"ambiguous normalized fallback choices rejected");
        var positions=new HashSet<string>();
        for(var seed=0;seed<64;seed++)
        {
            var result=BattleQuestionValidator.Freeze(bank.Questions[0],new BattleSeedRandom(seed));positions.Add(result.CorrectChoiceId);
            Check(result.Choices.Select(c=>c.ChoiceId).SequenceEqual(new[]{"c1","c2","c3","c4"})
                &&result.Choices.Single(c=>c.ChoiceId==result.CorrectChoiceId).Text==bank.Questions[0].Choices[0],"shuffle preserves exact key and assigns IDs afterwards: "+seed);
        }
        Check(positions.Count==4,"seeded shuffle coverage reaches all four answer positions");
    }
    private static async Task Gemini()
    {
        var plans=Catalog.Templates.Where(t=>t.Concept=="Printing").Take(1).Select(t=>new BattleTemplatePlan(t.Concept,t.Id)).ToArray();
        var valid=BattleProviderData.Batch([BattleProviderData.Candidate(Catalog.Templates.Single(t=>t.Id==plans[0].TemplateId))]);
        var handler=new BattleProviderHttp(async(request,ct)=>
        {
            Check(request.RequestUri!.Scheme=="https"&&request.RequestUri.Query==""&&request.Headers.Contains("x-goog-api-key"),"Gemini credential is header-only over HTTPS");
            var payload=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));using(payload)
            {
                var generation=payload.RootElement.GetProperty("generationConfig");
                Check(generation.GetProperty("maxOutputTokens").GetInt32()==4096&&generation.GetProperty("responseMimeType").GetString()=="application/json"
                    &&generation.TryGetProperty("responseJsonSchema",out _),"Battle uses separate 4096-token structured JSON generation");
                var prompt=payload.RootElement.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString()!;
                Check(!prompt.Contains("fixture-only-key")&&BattleTemplateCatalog.Concepts.All(prompt.Contains),"curriculum grounded prompt contains no credentials or student data");
            }
            return BattleProviderData.Envelope(valid);
        });
        var client=BattleProviderData.Gemini(handler);
        Check((await client.GenerateAsync(plans,CancellationToken.None)).Count==1&&handler.Calls==1,"one valid generation request yields one fresh batch");
        foreach(var content in new[]{"{","{}","{\"questions\":[]}","{\"questions\":null}"})
        {
            var failed=false;try{await BattleProviderData.Gemini(new BattleProviderHttp((_,_)=>Task.FromResult(BattleProviderData.Envelope(content)))).GenerateAsync(plans,CancellationToken.None);}
            catch(BattleQuestionUnavailableException){failed=true;}Check(failed,"malformed/incomplete candidate wrapper rejected");
        }
        var candidate=System.Text.Json.Nodes.JsonNode.Parse(valid)!;
        candidate["questions"]![0]!["sourceCode"]="model written code";
        Check((await BattleProviderData.Gemini(new BattleProviderHttp((_,_)=>Task.FromResult(BattleProviderData.Envelope(candidate.ToJsonString())))).GenerateAsync(plans,CancellationToken.None)).Count==0,
            "extra sourceCode field cannot enter template execution");
        candidate=System.Text.Json.Nodes.JsonNode.Parse(valid)!;candidate["questions"]![0]!["templateId"]="unsupported";
        Check((await BattleProviderData.Gemini(new BattleProviderHttp((_,_)=>Task.FromResult(BattleProviderData.Envelope(candidate.ToJsonString())))).GenerateAsync(plans,CancellationToken.None)).Count==0,
            "model cannot change the server-selected template family");
        foreach(var invalid in new[]{"{\"questions\":[{\"templateId\":\"print-parts-v1\"}]}",
            valid.Replace("\"choices\":", "\"proposedCorrectIndex\":0,\"choices\":",StringComparison.Ordinal)})
            Check((await BattleProviderData.Gemini(new BattleProviderHttp((_,_)=>Task.FromResult(BattleProviderData.Envelope(invalid)))).GenerateAsync(plans,CancellationToken.None)).Count==0,
                "missing fields and unsolicited model answer keys are rejected");
        foreach(var status in new[]{HttpStatusCode.BadRequest,HttpStatusCode.TooManyRequests,HttpStatusCode.InternalServerError})
        {
            var failed=false;try{await BattleProviderData.Gemini(new BattleProviderHttp((_,_)=>Task.FromResult(new HttpResponseMessage(status)))).GenerateAsync(plans,CancellationToken.None);}
            catch(BattleQuestionUnavailableException){failed=true;}Check(failed,"Gemini HTTP failure safely rejected: "+(int)status);
        }
        foreach(var response in new[]{BattleProviderData.Envelope(valid,"MAX_TOKENS"),new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(new string('x',65537))}})
        {
            var failed=false;try{await BattleProviderData.Gemini(new BattleProviderHttp((_,_)=>Task.FromResult(response))).GenerateAsync(plans,CancellationToken.None);}
            catch(BattleQuestionUnavailableException){failed=true;}Check(failed,"truncated/oversized provider response rejected");
        }
    }
    private static async Task Judge()
    {
        var t=Catalog.Templates.Single(t=>t.Id=="print-lines-v1");var q=BattleProviderData.Candidate(t);
        var expected=BattleProviderData.Oracle(t.Id,q.Parameters);
        var judge=new BattleTestJudge{Run=(_,_)=>Task.FromResult(new Judge0ExecutionResult(Judge0ExecutionStatus.Accepted,expected))};
        var validator=new BattleQuestionValidator(Catalog,Settings,judge,Options.Create(new Judge0Options()),new(Settings));
        Check(await validator.ValidateAsync(q,CancellationToken.None) is not null,"Judge accepted output derives the sole matching answer");
        foreach(var status in Enum.GetValues<Judge0ExecutionStatus>().Where(s=>s!=Judge0ExecutionStatus.Accepted))
        {judge.Run=(_,_)=>Task.FromResult(new Judge0ExecutionResult(status,expected));Check(await validator.ValidateAsync(q,CancellationToken.None) is null,"Judge failure rejected: "+status);}
        foreach(var output in new string?[]{null,"wrong"," "+expected,expected.ToLowerInvariant(),expected+new string(' ',129)})
        {judge.Run=(_,_)=>Task.FromResult(new Judge0ExecutionResult(Judge0ExecutionStatus.Accepted,output));Check(await validator.ValidateAsync(q,CancellationToken.None) is null,"invalid/missing/oversized output rejected before normalization");}
        judge.Run=(_,_)=>Task.FromResult(new Judge0ExecutionResult(Judge0ExecutionStatus.Accepted,expected.Replace("\n","\r\n")+" \r\n"));
        Check(await validator.ValidateAsync(q,CancellationToken.None) is not null,"CRLF and trailing whitespace normalize exactly");
        var calls=judge.Calls;
        foreach(var bad in new[]{q with{Choices=new[]{"wrong","a","b","c"}},q with{Choices=new[]{expected,expected+" ","x","y"}}})
            Check(await validator.ValidateAsync(bad,CancellationToken.None) is null,"no match/multiple normalized matches rejected");
        Check(judge.Calls==calls,"invalid candidates never consume execution capacity");
        var cap=new BattleQuestionValidator(Catalog,Settings,judge,Options.Create(new Judge0Options{MaxOutputCharacters=128}),new(Settings));
        Check(await cap.ValidateAsync(q,CancellationToken.None) is null,"Judge truncation cap must exceed Battle output cap");
        var http=new BattleProviderHttp(async(request,ct)=>
        {
            if(request.Method==HttpMethod.Post)
            {
                using var body=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));var root=body.RootElement;
                Check(root.GetProperty("language_id").GetInt32()==54&&root.GetProperty("cpu_time_limit").GetDecimal()==2
                    &&root.GetProperty("memory_limit").GetInt32()==131072&&root.GetProperty("stdin").GetString()=="",
                    "existing Judge0 abstraction sends configured C++ limits and empty stdin");
                return new(HttpStatusCode.OK){Content=JsonContent.Create(new{token="fixture-token"})};
            }
            return new(HttpStatusCode.OK){Content=JsonContent.Create(new{status=new{id=3},stdout=Convert.ToBase64String(Encoding.UTF8.GetBytes(expected+new string(' ',9000)))})};
        });
        var actual=new Judge0Client(new HttpClient(http){BaseAddress=new Uri("https://judge.example.invalid/")},Options.Create(new Judge0Options{PollIntervalMilliseconds=1}),NullLogger<Judge0Client>.Instance);
        var actualValidator=new BattleQuestionValidator(Catalog,Settings,actual,Options.Create(new Judge0Options()),new(Settings));
        Check(await actualValidator.ValidateAsync(q,CancellationToken.None) is null,"truncated 8000-character prefix cannot pass 128-character Battle limit");
        foreach(var invalid in new[]{q with{Choices=new[]{expected,"a","a","b"}},q with{Choices=new[]{expected,new string('x',129),"b","c"}},
            q with{Prompt=new string('x',401)},q with{Choices=new[]{expected,"a\0","b","c"}},q with{Parameters=JsonSerializer.SerializeToElement(new{first=1,second="Gold"})}})
            Check(!BattleQuestionValidator.TryOffline(Catalog,Settings,invalid,out _),"closed schema/size/plain-text validation rejects malformed candidate before execution");
        judge.Run=(_,_)=>throw new HttpRequestException("fixture provider error");
        Check(await validator.ValidateAsync(q,CancellationToken.None) is null,"Judge exception rejects candidate without leaking provider details");
    }
    private static async Task LimitsAndCancellation()
    {
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var q=BattleProviderData.Candidate(Catalog.Templates[0]);var judge=new BattleTestJudge();
        judge.Run=async(_,ct)=>{if(judge.Calls==2)entered.TrySetResult();await release.Task.WaitAsync(ct);return new(Judge0ExecutionStatus.Accepted,BattleProviderData.Oracle(q.TemplateId,q.Parameters));};
        using var limits=new BattleProviderLimits(Settings);
        var validator=new BattleQuestionValidator(Catalog,Settings,judge,Options.Create(new Judge0Options()),limits);
        var executions=Enumerable.Range(0,5).Select(_=>validator.ValidateAsync(q,CancellationToken.None)).ToArray();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));Check(judge.Calls==2&&judge.Peak==2,"Battle Judge0 concurrency is globally bounded to two");
        release.SetResult();await Task.WhenAll(executions);Check(judge.Calls==5&&judge.Peak==2,"queued executions preserve the shared limit");
        var clock=new BattleManualTime();var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler=new BattleProviderHttp(async(_,ct)=>{started.TrySetResult();await Task.Delay(Timeout.InfiniteTimeSpan,ct);throw new InvalidOperationException();});
        var plans=new[]{new BattleTemplatePlan("Printing",q.TemplateId)};
        var client=BattleProviderData.Gemini(handler,clock,limits);
        var pending=client.GenerateAsync(plans,CancellationToken.None);await started.Task;clock.Advance(TimeSpan.FromSeconds(15));
        var timed=false;try{await pending;}catch(BattleQuestionUnavailableException){timed=true;}Check(timed,"Gemini fifteen-second manual deadline is honored");
        var hold=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);started=new(TaskCreationOptions.RunContinuationsAsynchronously);
        var serial=new BattleProviderHttp(async(_,ct)=>{started.TrySetResult();await hold.Task.WaitAsync(ct);return BattleProviderData.Envelope(BattleProviderData.Batch([q]));});
        var first=BattleProviderData.Gemini(serial,shared:limits).GenerateAsync(plans,CancellationToken.None);await started.Task;
        using var cancel=new CancellationTokenSource();var second=BattleProviderData.Gemini(serial,shared:limits).GenerateAsync(plans,cancel.Token);
        Check(serial.Calls==1,"Gemini concurrency is globally bounded to one");cancel.Cancel();
        var propagated=false;try{await second;}catch(OperationCanceledException){propagated=true;}Check(propagated,"genuine queued provider cancellation propagates");
        hold.SetResult();await first;
        using var cancelled=new CancellationTokenSource();
        judge.Run=async(_,ct)=>{cancelled.Cancel();await Task.Delay(Timeout.InfiniteTimeSpan,ct);return new(Judge0ExecutionStatus.Accepted);};
        var cancelledJudge=false;try{await validator.ValidateAsync(q,cancelled.Token);}catch(OperationCanceledException){cancelledJudge=true;}
        Check(cancelledJudge&&limits.Judge0.CurrentCount==2,"genuine execution cancellation propagates and releases its acquired capacity");
    }
    private static async Task Preparation()
    {
        var outputs=new Dictionary<string,string>();var generator=new BattleFakeGenerator((plans,ct)=>
        {
            var list=plans.Select(p=>BattleProviderData.Candidate(Catalog.Templates.Single(t=>t.Id==p.TemplateId))).ToArray();
            foreach(var item in list){Catalog.TryRender(item,Settings,out var r);outputs[r.SourceCode]=BattleProviderData.Oracle(item.TemplateId,item.Parameters);}
            return Task.FromResult<IReadOnlyList<BattleQuestionCandidate>>(list);
        });
        var judge=new BattleTestJudge{Run=(source,_)=>Task.FromResult(new Judge0ExecutionResult(Judge0ExecutionStatus.Accepted,outputs[source]))};
        var service=BattleProviderData.Service(generator,judge);
        foreach(var count in new[]{1,3,5})
        {
            var result=await service.PrepareAsync(new(Guid.NewGuid(),count),CancellationToken.None);
            Check(result.Count==count&&result.Select(q=>BattleDifficultyPolicy.Level(BattleProviderData.SourceTemplates[q.SourceCode])).SequenceEqual(Enumerable.Range(1,count).Select(i=>(BattleDifficulty?)i)),"configured count and first-N difficulty progression: "+count);
        }
        Check(generator.Calls==3&&judge.Calls==9,"one fresh Gemini batch per preparation, no per-round generation");
        var fail=new BattleFakeGenerator((_,_)=>throw new BattleQuestionUnavailableException());
        var noJudge=new BattleTestJudge();var fallback=await BattleProviderData.Service(fail,noJudge).PrepareAsync(new(Guid.NewGuid(),5),CancellationToken.None);
        Check(fallback.Count==5&&noJudge.Calls==0,"Gemini outage serves full offline bank without Judge0 dependency");
        judge.Run=(_,_)=>Task.FromResult(new Judge0ExecutionResult(Judge0ExecutionStatus.RuntimeError));
        Check((await service.PrepareAsync(new(Guid.NewGuid(),5),CancellationToken.None)).Count==5,"Judge0 outage fills all concepts from fallback");
        var duplicates=new BattleFakeGenerator((plans,_)=>
        {
            var item=BattleProviderData.Candidate(Catalog.Templates.Single(t=>t.Id==plans[0].TemplateId));
            Catalog.TryRender(item,Settings,out var rendered);outputs[rendered.SourceCode]=BattleProviderData.Oracle(item.TemplateId,item.Parameters);
            return Task.FromResult<IReadOnlyList<BattleQuestionCandidate>>(Enumerable.Repeat(item,plans.Count).ToArray());
        });
        judge.Run=(source,_)=>Task.FromResult(new Judge0ExecutionResult(Judge0ExecutionStatus.Accepted,outputs[source]));var before=judge.Calls;
        var distinct=await BattleProviderData.Service(duplicates,judge).PrepareAsync(new(Guid.NewGuid(),5),CancellationToken.None);
        Check(judge.Calls==before+1&&distinct.Count==5&&distinct.Select(q=>q.SourceCode).Distinct().Count()==5
            &&distinct.Select(q=>JsonSerializer.Serialize(q.Choices.Select(c=>BattleQuestionJson.Normalize(c.Text)).Order(StringComparer.Ordinal))).Distinct().Count()==5,
            "duplicate candidates execute once and missing concepts receive distinct fallback codes and choice sets");
        using var stop=new CancellationTokenSource();stop.Cancel();var cancelled=false;
        try{await service.PrepareAsync(new(Guid.NewGuid(),5),stop.Token);}catch(OperationCanceledException){cancelled=true;}
        Check(cancelled,"cancelled preparation cannot start generation or silently select fallback");
    }
    private static bool Success(JsonElement reply)=>reply.GetProperty("success").GetBoolean();
    private static Task<JsonElement> Initialize(BattleWireClient client)=>client.Invoke("InitializeLobby",new{requestId=Guid.NewGuid()});
    private static Task<JsonElement> Find(BattleWireClient client)=>client.Invoke("FindOpponent",new{requestId=Guid.NewGuid()});
    private static Task WaitTimer(BattleHubFixture fixture,string utc)
    {
        var due=fixture.Clock.GetTimestamp()+(DateTimeOffset.Parse(utc)-fixture.Clock.GetUtcNow()).Ticks;
        return BattleFixture.Until(()=>fixture.Clock.HasTimerDue(due));
    }
    private static async Task AdvanceTo(BattleHubFixture fixture,string utc)
    {await WaitTimer(fixture,utc);fixture.Clock.Advance(DateTimeOffset.Parse(utc)-fixture.Clock.GetUtcNow());}
    private static BattleProviderHttp GeneratedHttp(ConcurrentDictionary<string,string> outputs,Func<CancellationToken,Task>? before=null)
        =>new(async(request,token)=>
        {
            if(before is not null)await before(token);
            using var document=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var prompt=document.RootElement.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString()!;
            using var input=JsonDocument.Parse(prompt);
            var candidates=input.RootElement.GetProperty("plans").EnumerateArray().Select(plan=>
                BattleProviderData.Candidate(Catalog.Templates.Single(t=>t.Id==plan.GetProperty("TemplateId").GetString()))).ToArray();
            foreach(var candidate in candidates)
            {
                Catalog.TryRender(candidate,Settings,out var rendered);
                outputs[rendered.SourceCode]=BattleProviderData.Oracle(candidate.TemplateId,candidate.Parameters);
            }
            return BattleProviderData.Envelope(BattleProviderData.Batch(candidates));
        });
    private static async Task RealTransport()
    {
        var outputs=new ConcurrentDictionary<string,string>();
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var http=GeneratedHttp(outputs,async token=>{entered.TrySetResult();await release.Task.WaitAsync(token);});
        var judge=new BattleTestJudge{Run=(source,_)=>Task.FromResult(new Judge0ExecutionResult(Judge0ExecutionStatus.Accepted,outputs[source]))};
        await using var fixture=await BattleHubFixture.Create(withPreparer:false,configure:(services,configuration)=>
        {
            configuration["CodingChallenges:Gemini:ApiKey"]="fixture-only-key";
            services.AddHttpClient(CodingBattleQuestionExtensions.GeminiClientName).ConfigurePrimaryHttpMessageHandler(()=>http);
            services.AddSingleton<IJudge0Client>(judge);
        });
        var a=await fixture.Connect("a");var b=await fixture.Connect("b");
        Check(Success(await Initialize(a))&&Success(await Initialize(b)),"real pipeline uses existing JWT/account/certificate authorization");
        Check(Success(await Find(a))&&Success(await Find(b)),"two actual SignalR clients start real preparation");
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(a.Data("CountdownStarted").Length==0&&b.Data("CountdownStarted").Length==0&&judge.Calls==0,"no countdown before provider batch and all validations finish");
        release.SetResult();
        var countdown=await a.Event("CountdownStarted");await b.Event("CountdownStarted");
        Check(http.Calls==1&&judge.Calls==5,"all five questions verified before the synchronized countdown");
        await AdvanceTo(fixture,countdown.GetProperty("battleStartsAtUtc").GetString()!);
        var concepts=new HashSet<string>();var publicIds=new HashSet<string>();
        for(var number=1;number<=5;number++)
        {
            var round=await a.Event("RoundStarted",r=>r.GetProperty("roundNumber").GetInt32()==number);
            var other=await b.Event("RoundStarted",r=>r.GetProperty("roundNumber").GetInt32()==number);
            Check(round.GetRawText()==other.GetRawText(),"identical immutable question/choice order in both real clients, round "+number);
            var question=round.GetProperty("question");concepts.Add(question.GetProperty("concept").GetString()!);
            publicIds.Add(question.GetProperty("questionId").GetString()!);
            Check(!question.TryGetProperty("correctChoiceId",out _)&&!question.TryGetProperty("explanation",out _)
                &&!question.TryGetProperty("expectedOutput",out _),"no private key/output/explanation before round closure, round "+number);
            var source=question.GetProperty("sourceCode").GetString()!;
            // A deduplicated fallback may replace a generated question with the same choice set.
            var expected=outputs.TryGetValue(source,out var output)?output:
                BattleProviderData.FallbackBank().Questions.Single(q=>q.Rendered.SourceCode==source).Rendered.ExpectedOutput;
            var correct=question.GetProperty("choices").EnumerateArray().Single(c=>BattleQuestionJson.Normalize(c.GetProperty("text").GetString()!)==BattleQuestionJson.Normalize(expected))
                .GetProperty("choiceId").GetString()!;
            var request=new{requestId=Guid.NewGuid(),roomId=round.GetProperty("roomId"),roundId=round.GetProperty("roundId"),choiceId=correct};
            Check(Success(await a.Invoke("SubmitAnswer",request))&&Success(await b.Invoke("SubmitAnswer",request with {requestId=Guid.NewGuid()})),"shuffled public identifiers score correctly, round "+number);
            var closed=await a.Event("RoundClosed",r=>r.GetProperty("roundNumber").GetInt32()==number);await b.Event("RoundClosed",r=>r.GetProperty("roundNumber").GetInt32()==number);
            Check(closed.GetProperty("correctChoiceId").GetString()==correct&&closed.GetProperty("explanation").GetString()!.Length>0
                &&closed.GetProperty("results").EnumerateArray().All(p=>p.GetProperty("totalScore").GetInt32()==number),"private answer revealed only at close; exactly one point each, round "+number);
            Check(http.Calls==1&&judge.Calls==5,"no provider dependency during active rounds, round "+number);
            await AdvanceTo(fixture,closed.GetProperty(number==5?"matchResultAtUtc":"nextRoundStartsAtUtc").GetString()!);
        }
        var finished=await a.Event("MatchFinished");await b.Event("MatchFinished");
        Check(concepts.Count>=3&&publicIds.Count==5&&finished.GetProperty("winnerPlayerId").ValueKind==JsonValueKind.Null,"full progressive match ends as a draw with varied concepts and unique questions");
        await fixture.AssertLearningUnchanged();
    }
    private static async Task ReserveFallback()
    {
        // Noncooperative HTTP models a provider completing after the coordinator's cutoff.
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var http=new BattleProviderHttp((_,_)=>{entered.TrySetResult();return release.Task;});
        var judge=new BattleTestJudge();
        await using(var fixture=await BattleHubFixture.Create(withPreparer:false,configure:(services,configuration)=>
        {
            configuration["CodingChallenges:Gemini:ApiKey"]="fixture-only-key";
            services.AddHttpClient(CodingBattleQuestionExtensions.GeminiClientName).ConfigurePrimaryHttpMessageHandler(()=>http);
            services.AddSingleton<IJudge0Client>(judge);
        }))
        {
            try
            {
                var a=await fixture.Connect("a");var b=await fixture.Connect("b");await Initialize(a);await Initialize(b);await Find(a);await Find(b);
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                fixture.Clock.Advance(TimeSpan.FromSeconds(28));
                await a.Event("CountdownStarted");await b.Event("CountdownStarted");
                Check(http.Calls==1&&judge.Calls==0,"provider cutoff uses verified bank inside finalization reserve without new provider calls");
                release.TrySetResult(BattleProviderData.Envelope("{}"));
                await BattleFixture.Until(()=>fixture.App.Services.GetRequiredService<BattleProviderLimits>().Gemini.CurrentCount==1);
                Check(a.Data("CountdownStarted").Length==1&&a.Data("BattleCancelled").Length==0,"late provider result cannot replace the finalized batch");
            }
            finally{release.TrySetResult(BattleProviderData.Envelope("{}"));}
        }
        entered=new(TaskCreationOptions.RunContinuationsAsynchronously);release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        http=new((_,_)=>{entered.TrySetResult();return release.Task;});
        await using(var fixture=await BattleHubFixture.Create(withPreparer:false,configure:(services,configuration)=>
        {
            configuration["CodingChallenges:Gemini:ApiKey"]="fixture-only-key";
            services.AddHttpClient(CodingBattleQuestionExtensions.GeminiClientName).ConfigurePrimaryHttpMessageHandler(()=>http);
            services.AddSingleton<IJudge0Client>(judge);
        }))
        {
            try
            {
                var a=await fixture.Connect("a");var b=await fixture.Connect("b");await Initialize(a);await Initialize(b);await Find(a);await Find(b);
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));var match=await a.Event("MatchFound");
                Check(Success(await a.Invoke("LeaveBattle",new{requestId=Guid.NewGuid(),roomId=match.GetProperty("roomId")})),"withdrawal cancels real provider preparation");
                await b.Event("BattleCancelled");fixture.Clock.Advance(TimeSpan.FromSeconds(28));release.TrySetResult(BattleProviderData.Envelope("{}"));
                await BattleFixture.Until(()=>fixture.App.Services.GetRequiredService<BattleProviderLimits>().Gemini.CurrentCount==1);
                Check(a.Data("CountdownStarted").Length==0&&b.Data("CountdownStarted").Length==0&&judge.Calls==0,"cancelled room cannot use cutoff fallback or resurrect from late provider");
                await fixture.AssertLearningUnchanged();
            }
            finally{release.TrySetResult(BattleProviderData.Envelope("{}"));}
        }
        await using(var fixture=await BattleHubFixture.Create(withPreparer:false,configure:(services,configuration)=>
        {
            services.AddSingleton(new BattleFallbackBank(Catalog,Settings,"{}",false));
        }))
        {
            var a=await fixture.Connect("a");var reply=await Initialize(a);
            Check(!Success(reply)&&reply.GetProperty("error").GetProperty("code").GetString()=="BATTLE_UNAVAILABLE","invalid embedded bank disables Battle safely");
            using var request=new HttpRequestMessage(HttpMethod.Get,"/api/battle-test/protected");request.Headers.Authorization=new("Bearer",fixture.ApplicationToken("a"));
            using var response=await fixture.Http.SendAsync(request);
            Check(response.StatusCode==HttpStatusCode.OK,"invalid Battle configuration does not disable other authenticated APIs");
        }
    }
    private static async Task PreparationIsolationAndDeadline()
    {
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var http=new BattleProviderHttp((_,_)=>{entered.TrySetResult();return release.Task;});
        var judge=new BattleTestJudge();
        await using(var fixture=await BattleHubFixture.Create(withPreparer:false,configure:(services,configuration)=>
        {
            configuration["CodingChallenges:Gemini:ApiKey"]="fixture-only-key";
            services.AddHttpClient(CodingBattleQuestionExtensions.GeminiClientName).ConfigurePrimaryHttpMessageHandler(()=>http);
            services.AddSingleton<IJudge0Client>(judge);
        }))
        {
            try
            {
                var a=await fixture.Connect("a");var b=await fixture.Connect("b");var c=await fixture.Connect("c");var d=await fixture.Connect("d");
                foreach(var client in new[]{a,b,c,d})await Initialize(client);
                await Find(a);await Find(b);await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));await Find(c);await Find(d);
                var ab=await a.Event("MatchFound");var cd=await c.Event("MatchFound");
                Check(ab.GetProperty("roomId").GetString()!=cd.GetProperty("roomId").GetString()&&http.Calls==1,"independent rooms share one bounded preparation/provider slot");
                var due=fixture.Clock.GetTimestamp()+TimeSpan.FromSeconds(28).Ticks;
                await BattleFixture.Until(()=>fixture.Clock.TimerRegistrations(due)>=2);
                fixture.Clock.Advance(TimeSpan.FromSeconds(28));
                var first=await a.Event("CountdownStarted");var second=await c.Event("CountdownStarted");
                Check(first.GetProperty("roomId").GetString()==ab.GetProperty("roomId").GetString()
                    &&second.GetProperty("roomId").GetString()==cd.GetProperty("roomId").GetString()
                    &&http.Calls==1&&judge.Calls==0,"both active and queued preparations finalize separate banks within their reserve");
                await a.Invoke("LeaveBattle",new{requestId=Guid.NewGuid(),roomId=ab.GetProperty("roomId")});await b.Event("BattleCancelled");
                Check(c.Data("BattleCancelled").Length==0&&d.Data("BattleCancelled").Length==0,"cancelling one prepared room leaves its independent room intact");
            }
            finally{release.TrySetResult(BattleProviderData.Envelope("{}"));}
        }
        // The two-second reserve includes the final real account/certificate recheck, not just bank selection.
        var checking=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fallbackHttp=new BattleProviderHttp((_,_)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        await using(var fixture=await BattleHubFixture.Create(withPreparer:false,configure:(services,configuration)=>
        {
            configuration["CodingChallenges:Gemini:ApiKey"]="fixture-only-key";
            services.AddHttpClient(CodingBattleQuestionExtensions.GeminiClientName).ConfigurePrimaryHttpMessageHandler(()=>fallbackHttp);
            services.AddSingleton<IJudge0Client>(judge);
        }))
        {
            var a=await fixture.Connect("a");var b=await fixture.Connect("b");await Initialize(a);await Initialize(b);await Find(a);
            fixture.AccessBarrier.Before=async(_,token)=>
            {
                if(fixture.Engine.Snapshot().Rooms>0){checking.TrySetResult();await Task.Delay(Timeout.InfiniteTimeSpan,token);}
            };
            await Find(b);await checking.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var due=fixture.Clock.GetTimestamp()+TimeSpan.FromSeconds(30).Ticks;
            await BattleFixture.Until(()=>fixture.Clock.HasTimerDue(due));fixture.Clock.Advance(TimeSpan.FromSeconds(30));
            var cancelled=await a.Event("BattleCancelled");await b.Event("BattleCancelled");
            Check(cancelled.GetProperty("reason").GetString()=="PreparationFailed"&&a.Data("CountdownStarted").Length==0,
                "absolute preparation deadline cancels unresolved final access checks instead of starting a late match");
        }
    }
}
