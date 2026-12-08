using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CodyPlus.BLL.Services.CodingBattle;
using CodyPlus.BLL.Services.CodingChallenges;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

internal sealed class BattleProviderHttp(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    public int Calls;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
    {Interlocked.Increment(ref Calls);return send(request,token);}
}
internal sealed class BattleTestJudge : IJudge0Client
{
    public int Calls,Active,Peak;
    public Func<string,CancellationToken,Task<Judge0ExecutionResult>> Run = (_,_)=>Task.FromResult(new Judge0ExecutionResult(Judge0ExecutionStatus.ProviderError));
    public async Task<Judge0ExecutionResult> ExecuteAsync(string source,string? input,CancellationToken token)
    {
        if(input!="")throw new InvalidOperationException("Battle must use empty stdin.");
        Interlocked.Increment(ref Calls);var current=Interlocked.Increment(ref Active);
        int before;do{before=Peak;if(current<=before)break;}while(Interlocked.CompareExchange(ref Peak,current,before)!=before);
        try{return await Run(source,token);}finally{Interlocked.Decrement(ref Active);}
    }
}
internal sealed class BattleSeedRandom(int seed) : IBattleRandom
{
    private readonly Random random=new(seed);
    public int Next(int max){lock(random)return random.Next(max);}
}
internal static class BattleProviderData
{
    public static readonly BattleTemplateCatalog Catalog=new();
    public static readonly BattleQuestionOptions Limits=new();
    public static readonly ConcurrentDictionary<string,string> SourceTemplates=new(StringComparer.Ordinal);
    public static Dictionary<string,object> Parameters(BattleTemplateDefinition template,bool maximum=false) => template.Parameters.ToDictionary(
        p=>p.Key,p=>(object)(p.Value.Values is not null?p.Value.Values[maximum?p.Value.Values.Count-1:0]
            :(object)(maximum?p.Value.Maximum:p.Value.Minimum)));
    public static Dictionary<string,object> ProfileParameters(BattleTemplateDefinition template,bool maximum=false)
    {
        var p=Parameters(template,maximum);
        if(template.Id=="rectangle-v1"&&!maximum){p["length"]=2;p["width"]=2;}
        if(template.Id=="copied-product-v1"&&!maximum){p["a"]=2;p["b"]=2;}
        if(template.Id=="for-repeat-v1")p["count"]=maximum?3:2;
        if(template.Id is "for-counter-v1" or "for-after-v1")p["count"]=maximum?5:3;
        if(template.Id is "array-direct-v1" or "array-index-v1" or "array-copy-v1")
            for(var i=0;i<5;i++)p[new[]{"a","b","c","d","e"}[i]]=i+(maximum?5:0);
        if(template.Id=="array-copy-v1")p["next"]=maximum?3:1;
        if(template.Id=="array-branch-total-v1"){p["a"]=1;p["b"]=2;p["c"]=6;}
        return p;
    }
    // Exercise the production integrity/verification gate. The expanded bank now has approved live evidence.
    public static BattleFallbackBank FallbackBank()
    {
        var text=BattleTemplateCatalog.ReadResource("fallback-questions.json");
        var hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text.Replace("\r\n","\n",StringComparison.Ordinal))));
        if(hash!=BattleFallbackBank.IntegrityHash)throw new InvalidOperationException("Offline fallback resource integrity mismatch.");
        var bank=new BattleFallbackBank(Catalog,Limits);
        if(!bank.IsValid)throw new InvalidOperationException("Verified offline fallback bank failed production validation.");
        foreach(var q in bank.Questions)SourceTemplates[q.Rendered.SourceCode]=q.Rendered.TemplateId;
        return bank;
    }
    public static string Oracle(string id,JsonElement p)
    {
        int V(string key)=>p.GetProperty(key).GetInt32();string W(string key)=>p.GetProperty(key).GetString()!;
        switch(id)
        {
            case "print-parts-v1":return W("left")+" "+W("right");
            case "print-lines-v1":return W("first")+"\n"+W("second");
            case "print-number-v1":return W("label")+" "+V("number");
            case "rectangle-v1":return (V("length")*V("width")).ToString();
            case "copied-product-v1":return (V("a")*V("b")).ToString();
            case "reassigned-sum-v1":return (V("a")+V("b")+V("delta")).ToString();
            case "if-else-v1":case "inverse-if-v1":return V("points")<V("threshold")?"Bronze":"Gold";
            case "branch-value-v1":return (V("points")<V("threshold")?V("low"):V("high")).ToString();
            case "for-repeat-v1":var repeated="";for(var i=0;i<V("count");i++)repeated+=W("label")+"\n";return repeated;
            case "for-counter-v1":var values=new List<int>();var counter=V("start");for(var i=0;i<V("count");i++){values.Add(counter);counter+=V("descending")==0?1:-1;}return string.Join(" ",values)+" ";
            case "for-after-v1":var after=V("start");for(var i=0;i<V("count");i++)after++;return after.ToString();
            case "for-accumulate-v1":var total=V("initial");var end=V("start")+V("count");for(var i=V("start");i<end;i++)total+=i;return total.ToString();
            case "sequential-branches-v1":var x=V("seed");var y=V("initial");if(x<V("threshold"))x+=V("step");else x--;if(x>=V("threshold"))y+=x;else y-=x;return x+" "+y;
            case "array-branch-total-v1":var sum=V("initial");foreach(var element in new[]{V("a"),V("b"),V("c")}){if(element<V("threshold"))sum+=element;else sum--;}return sum.ToString();
            default:
                var array=new[]{V("a"),V("b"),V("c"),V("d"),V("e")};
                return id switch{"array-direct-v1"=>array[V("index")].ToString(),"array-index-v1"=>array[V("base")+1].ToString(),
                    "array-copy-v1"=>array[V("index")]+" "+array[V("next")],_=>throw new InvalidOperationException("Unsupported oracle template.")};
        }
    }
    public static BattleQuestionCandidate Candidate(BattleTemplateDefinition template,Dictionary<string,object>? parameters=null)
    {
        var json=JsonSerializer.SerializeToElement(parameters??ProfileParameters(template));
        var expected=Oracle(template.Id,json);var choices=new List<string>{expected};
        for(var n=101;choices.Count<4;n++)if(!choices.Select(BattleQuestionJson.Normalize).Contains(n.ToString()))choices.Add(n.ToString());
        var candidate=new BattleQuestionCandidate(template.Id,json,BattleTemplateCatalog.Prompt,choices);
        if(Catalog.TryRender(candidate,Limits,out var rendered))SourceTemplates[rendered.SourceCode]=template.Id;
        return candidate;
    }
    public static object Private(BattleQuestionCandidate c)=>new{templateId=c.TemplateId,parameters=c.Parameters,prompt=c.Prompt,choices=c.Choices};
    public static HttpResponseMessage Envelope(string content,string finish="STOP")=>new(HttpStatusCode.OK)
    {Content=JsonContent.Create(new{candidates=new[]{new{finishReason=finish,content=new{parts=new[]{new{text=content}}}}}})};
    public static string Batch(IEnumerable<BattleQuestionCandidate> candidates)=>JsonSerializer.Serialize(new{questions=candidates.Select(Private)});
    public static GeminiBattleQuestionClient Gemini(HttpMessageHandler handler,BattleManualTime? clock=null,BattleProviderLimits? shared=null,
        BattleQuestionOptions? limits=null)
    {
        var settings=limits??Limits;
        return new(new HttpClient(handler),Options.Create(new GeminiOptions{ApiKey="fixture-only-key",BaseUrl="https://provider.example.invalid/v1beta/"}),
            settings,Catalog,shared??new(settings),clock??new(),NullLogger<GeminiBattleQuestionClient>.Instance);
    }
    public static BattleQuestionService Service(IBattleGeminiClient gemini,BattleTestJudge judge,IBattleRandom? random=null,BattleFallbackBank? bank=null)
    {
        bank??=FallbackBank();var options=Options.Create(new Judge0Options());
        var availability=new BattleQuestionAvailability(Catalog,bank,Limits,options);
        return new(Catalog,bank,Limits,gemini,new(Catalog,Limits,judge,options,new(Limits)),random??new BattleSeedRandom(42),availability);
    }
}
internal sealed class BattleFakeGenerator(Func<IReadOnlyList<BattleTemplatePlan>,CancellationToken,Task<IReadOnlyList<BattleQuestionCandidate>>> generate):IBattleGeminiClient
{
    public int Calls;
    public Task<IReadOnlyList<BattleQuestionCandidate>> GenerateAsync(IReadOnlyList<BattleTemplatePlan> plans,CancellationToken token)
    {Calls++;return generate(plans,token);}
}
