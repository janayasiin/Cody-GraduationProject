using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;

namespace CodyPlus.BLL.Services.CodingBattle;

public sealed record BattleParameter(int Minimum, int Maximum, IReadOnlyList<string>? Values = null);
public sealed record BattleTemplateDefinition(string Id, string Concept, string Family, IReadOnlyDictionary<string, BattleParameter> Parameters);
public sealed class BattleTemplateCatalog
{
    // Reviewed generation contracts; execution still comes exclusively from TryRender.
    public static string GenerationSemantics(string id) => id switch
    {
        "print-parts-v1" => "Print left, exactly one ASCII space, then right. No newline.",
        "print-lines-v1" => "Print first, one LF newline, then second. No final newline.",
        "print-number-v1" => "Print label, exactly one ASCII space, then number in decimal. No newline.",
        "rectangle-v1" => "Initialize length and width; print length * width in decimal.",
        "copied-product-v1" => "Copy a into a scalar; multiply that copy by b; print a * b.",
        "reassigned-sum-v1" => "Initialize x=a and y=b; assign x=x+delta; print a+delta+b.",
        "if-else-v1" => "If points >= threshold print Gold, otherwise Bronze.",
        "inverse-if-v1" => "If points < threshold print Bronze, otherwise Gold.",
        "branch-value-v1" => "If points >= threshold assign reward=high, otherwise reward=low; print reward.",
        "for-repeat-v1" => "Repeat count times: print label followed by LF, including the final iteration.",
        "for-counter-v1" => "Print count counter values starting at start; descending=0 increments by 1, descending=1 decrements by 1. Print one ASCII space after every value, including the last.",
        "for-after-v1" => "Initialize external i=start; increment i count times; print the terminating value start+count.",
        "array-direct-v1" => "Initialize values={a,b,c,d,e}; print values[index], with zero-based indexing.",
        "array-index-v1" => "Initialize values={a,b,c,d,e}, i=base; print values[i+1], not values[i].",
        "array-copy-v1" => "Copy values[index] to a scalar, then change the index to next. Print the saved copy, one ASCII space, then values[next].",
        "for-accumulate-v1" => "Initialize total=initial. For count iterations starting at i=start, add i to total then increment i. Print the final total without spaces or newline.",
        "sequential-branches-v1" => "Initialize x=seed and y=initial. If x<threshold assign x=x+step, otherwise x=x-1. Then if the changed x>=threshold assign y=y+x, otherwise y=y-x. Print changed x, one ASCII space, then changed y; no newline.",
        "array-branch-total-v1" => "Initialize values[3]={a,b,c} and total=initial. For i=0,1,2: if values[i]<threshold add values[i] to total, otherwise subtract 1. Print the final total without spaces or newline.",
        _ => throw new BattleQuestionUnavailableException()
    };
    public const string Prompt = "ما مخرجات هذا البرنامج؟";
    public static readonly IReadOnlyList<string> Concepts = Array.AsReadOnly(new[] { "Printing", "VariablesArithmetic", "Conditions", "ForLoops", "Arrays" });
    public IReadOnlyList<BattleTemplateDefinition> Templates { get; }
    public string CurriculumJson { get; }
    public bool IsValid { get; }
    public BattleTemplateCatalog(string? curriculumJson = null)
    {
        CurriculumJson = curriculumJson ?? ReadResource("curriculum.json");
        try
        {
            using var doc = JsonDocument.Parse(CurriculumJson, new JsonDocumentOptions { MaxDepth = 16 });
            var root = doc.RootElement;
            if (!BattleQuestionJson.Keys(root,"version","concepts","templates") || root.GetProperty("version").GetInt32()!=1
                || root.GetProperty("concepts").EnumerateArray().Select(v=>v.GetProperty("concept").GetString()).Order()
                    .SequenceEqual(Concepts.Order()) == false) throw new BattleQuestionUnavailableException();
            var list = root.GetProperty("templates").EnumerateArray().Select(v => Definition(v.GetProperty("id").GetString()!,
                v.GetProperty("concept").GetString()!, v.GetProperty("family").GetString()!)).ToArray();
            if (list.Length != 18 || list.Select(t=>t.Id).Distinct().Count()!=18
                || Concepts.Any(c=>list.Count(t=>t.Concept==c)<3 || list.Where(t=>t.Concept==c).Select(t=>t.Family).Distinct().Count()!=list.Count(t=>t.Concept==c))
                || list.Any(t=>BattleDifficultyPolicy.Level(t.Id) is null))
                throw new BattleQuestionUnavailableException();
            Templates = Array.AsReadOnly(list); IsValid = true;
        }
        catch (Exception) { Templates = []; IsValid = false; }
    }
    public static string ReadResource(string name)
    {
        using var stream = typeof(BattleTemplateCatalog).Assembly.GetManifestResourceStream("CodyPlus.BLL.Services.CodingBattle.Resources."+name);
        if (stream is null || stream.Length > 65536) return "";
        using var reader = new StreamReader(stream); return reader.ReadToEnd();
    }
    private static BattleTemplateDefinition Definition(string id, string concept, string family)
    {
        var word = new BattleParameter(0,0,Array.AsReadOnly(new[]{"Cody","Plus","Hello","Gold","Bronze"}));
        var specs = new Dictionary<string,BattleParameter>(StringComparer.Ordinal);
        void Number(string name,int min,int max)=>specs.Add(name,new(min,max));
        string expected;
        switch(id)
        {
            case "print-parts-v1": expected="Printing";specs.Add("left",word);specs.Add("right",word);break;
            case "print-lines-v1": expected="Printing";specs.Add("first",word);specs.Add("second",word);break;
            case "print-number-v1": expected="Printing";specs.Add("label",word);Number("number",0,20);break;
            case "rectangle-v1": expected="VariablesArithmetic";Number("length",1,9);Number("width",1,9);break;
            case "copied-product-v1": expected="VariablesArithmetic";Number("a",1,9);Number("b",1,9);break;
            case "reassigned-sum-v1": expected="VariablesArithmetic";Number("a",-10,10);Number("b",-10,10);Number("delta",-5,5);break;
            case "if-else-v1": case "inverse-if-v1": case "branch-value-v1":
                expected="Conditions";Number("points",0,100);Number("threshold",0,100);
                if(id=="branch-value-v1"){Number("high",10,20);Number("low",0,9);} break;
            case "for-repeat-v1": expected="ForLoops";Number("count",1,5);specs.Add("label",word);break;
            case "for-counter-v1": expected="ForLoops";Number("start",0,5);Number("count",1,5);Number("descending",0,1);break;
            case "for-after-v1": expected="ForLoops";Number("start",0,5);Number("count",1,5);break;
            case "for-accumulate-v1": expected="ForLoops";Number("start",1,3);Number("count",3,4);Number("initial",1,5);break;
            case "sequential-branches-v1": expected="Conditions";Number("seed",1,6);Number("initial",1,5);Number("step",1,3);Number("threshold",2,7);break;
            case "array-branch-total-v1": expected="Arrays";Number("a",1,6);Number("b",1,6);Number("c",1,6);Number("threshold",2,5);Number("initial",1,3);break;
            case "array-direct-v1": case "array-index-v1": case "array-copy-v1":
                expected="Arrays";foreach(var key in new[]{"a","b","c","d","e"})Number(key,0,9);
                if(id=="array-index-v1")Number("base",0,3);else Number("index",0,4);
                if(id=="array-copy-v1")Number("next",0,4);break;
            default: throw new BattleQuestionUnavailableException();
        }
        if(concept!=expected || string.IsNullOrWhiteSpace(family))throw new BattleQuestionUnavailableException();
        return new(id,concept,family,new ReadOnlyDictionary<string,BattleParameter>(specs));
    }
    public bool TryRender(BattleQuestionCandidate candidate, BattleQuestionOptions options, out BattleRenderedQuestion rendered)
    {
        rendered=null!;
        var template=Templates.SingleOrDefault(t=>t.Id==candidate.TemplateId);
        if(!IsValid || !options.IsValid || template is null || candidate.Parameters.ValueKind!=JsonValueKind.Object
            || !BattleQuestionJson.Keys(candidate.Parameters,template.Parameters.Keys.ToArray()))return false;
        foreach(var (name,spec) in template.Parameters)
        {
            var value=candidate.Parameters.GetProperty(name);
            if(spec.Values is not null)
            { if(value.ValueKind!=JsonValueKind.String || !spec.Values.Contains(value.GetString()!,StringComparer.Ordinal))return false; }
            else if(value.ValueKind!=JsonValueKind.Number || !value.TryGetInt32(out var number)||number<spec.Minimum||number>spec.Maximum)return false;
        }
        int N(string key)=>candidate.Parameters.GetProperty(key).GetInt32();
        string S(string key)=>candidate.Parameters.GetProperty(key).GetString()!;
        string I(int value)=>value.ToString(CultureInfo.InvariantCulture);
        string F(FormattableString value)=>FormattableString.Invariant(value);
        var id=template.Id;string code;string output;string explanation;
        if(id=="print-parts-v1"){output=S("left")+" "+S("right");explanation="The stream prints the left part, one space, then the right part.";}
        else if(id=="print-lines-v1"){output=S("first")+"\n"+S("second");explanation="The first statement ends its line; the second prints on the next line.";}
        else if(id=="print-number-v1"){output=S("label")+" "+I(N("number"));explanation="The stream combines the text, a space, and the integer literal.";}
        else if(id=="rectangle-v1"){output=I(N("length")*N("width"));explanation="The initialized length and width are multiplied before area is printed.";}
        else if(id=="copied-product-v1"){output=I(N("a")*N("b"));explanation="The copy keeps the original operand value and is multiplied by the factor.";}
        else if(id=="reassigned-sum-v1"){output=I(N("a")+N("delta")+N("b"));explanation="x changes first; the sum uses the changed x and the unchanged y.";}
        else if(id is "if-else-v1" or "inverse-if-v1" or "branch-value-v1")
        {
            var gold=N("points")>=N("threshold");

            if(id=="branch-value-v1"){output=I(gold?N("high"):N("low"));explanation="Both branches initialize reward; the comparison selects the value printed afterwards.";}
            else{output=gold?"Gold":"Bronze";explanation="A value at or above the threshold selects Gold; a smaller value selects Bronze.";}
        }
        else if(id=="for-repeat-v1"){output=string.Concat(Enumerable.Repeat(S("label")+"\n",N("count")));explanation=F($"The loop executes {N("count")} times and prints one line each time.");}
        else if(id=="for-counter-v1"){var down=N("descending")==1;output=string.Concat(Enumerable.Range(0,N("count")).Select(i=>I(N("start")+(down?-i:i))+" "));explanation="The counter is printed before each update; the strict bound determines the last printed value.";}
        else if(id=="for-after-v1"){output=I(N("start")+N("count"));explanation="The external counter is printed after it reaches the terminating bound.";}
        else if(id=="for-accumulate-v1")
        {

            output=I(N("initial")+N("count")*(2*N("start")+N("count")-1)/2);
            explanation="Each iteration adds the current counter to the running total before the counter changes; print only the final total.";
        }
        else if(id=="sequential-branches-v1")
        {
            var x=N("seed")<N("threshold")?N("seed")+N("step"):N("seed")-1;
            var y=x>=N("threshold")?N("initial")+x:N("initial")-x;

            output=I(x)+" "+I(y);
            explanation="The first branch changes x. Evaluate the second comparison using that changed x, update y, then print x and y.";
        }
        else if(id=="array-branch-total-v1")
        {
            var values=new[]{N("a"),N("b"),N("c")};

            output=I(N("initial")+values.Sum(v=>v<N("threshold")?v:-1));
            explanation="Read indices 0, 1 and 2 in order. Each small element is added; each other element subtracts one. Carry the total between iterations.";
        }
        else
        {
            var array=new[]{N("a"),N("b"),N("c"),N("d"),N("e")};

            if(id=="array-direct-v1"){output=I(array[N("index")]);explanation="Array indexing starts at zero; the selected initialized element is printed.";}
            else if(id=="array-index-v1"){output=I(array[N("base")+1]);explanation="The scalar index expression is evaluated before reading the array.";}
            else{output=I(array[N("index")])+" "+I(array[N("next")]);explanation="The scalar copy keeps the first element value when the index changes for the second read.";}
        }
        code=RenderProgram(id,N,S,I);
        if(code.Length>options.Questions.MaxSourceCodeCharacters || output.Length>options.Questions.MaxOutputCharacters || explanation.Length>options.Questions.MaxExplanationCharacters)return false;
        var fingerprint=id+":"+JsonSerializer.Serialize(candidate.Parameters.EnumerateObject().OrderBy(p=>p.Name,StringComparer.Ordinal).ToDictionary(p=>p.Name,p=>p.Value));
        rendered=new(id,template.Concept,code,output,explanation,fingerprint);return true;
    }

    // Display formatting belongs to trusted templates, never to model-generated source.
    private static string RenderProgram(string id,Func<string,int> n,Func<string,string> s,Func<int,string> number)
    {
        string F(FormattableString value)=>FormattableString.Invariant(value);
        string Lines(params string[] lines)=>string.Join("\n",lines);
        var array=id.StartsWith("array-",StringComparison.Ordinal)
            ?string.Join(", ",(id=="array-branch-total-v1"?new[]{"a","b","c"}:new[]{"a","b","c","d","e"}).Select(k=>number(n(k)))):"";
        var body=id switch
        {
            "print-parts-v1"=>F($"    cout << \"{s("left")}\" << \" \" << \"{s("right")}\";"),
            "print-lines-v1"=>Lines(F($"    cout << \"{s("first")}\\n\";"),F($"    cout << \"{s("second")}\";")),
            "print-number-v1"=>F($"    cout << \"{s("label")} \" << {n("number")};"),
            "rectangle-v1"=>Lines(F($"    int length = {n("length")};"),F($"    int width = {n("width")};"),"", "    int area = length * width;","    cout << area;"),
            "copied-product-v1"=>Lines(F($"    int original = {n("a")};"),"    int copy = original;",F($"    int factor = {n("b")};"),"", "    int result = copy * factor;","    cout << result;"),
            "reassigned-sum-v1"=>Lines(F($"    int x = {n("a")};"),F($"    int y = {n("b")};"),"",F($"    x = x + ({n("delta")});"),"    int sum = x + y;","    cout << sum;"),
            "if-else-v1" or "inverse-if-v1"=>Lines(F($"    int points = {n("points")};"),F($"    int threshold = {n("threshold")};"),"",
                id=="if-else-v1"?"    if (points >= threshold) {":"    if (points < threshold) {",
                id=="if-else-v1"?"        cout << \"Gold\";":"        cout << \"Bronze\";","    } else {",
                id=="if-else-v1"?"        cout << \"Bronze\";":"        cout << \"Gold\";","    }"),
            "branch-value-v1"=>Lines(F($"    int points = {n("points")};"),F($"    int threshold = {n("threshold")};"),"    int reward;","",
                "    if (points >= threshold) {",F($"        reward = {n("high")};"),"    } else {",F($"        reward = {n("low")};"),"    }","","    cout << reward;"),
            "for-repeat-v1"=>Lines(F($"    for (int i = 0; i < {n("count")}; ++i) {{"),F($"        cout << \"{s("label")}\\n\";"),"    }"),
            "for-counter-v1"=>Lines(F($"    for (int i = {n("start")}; i {(n("descending")==1?">":"<")} {n("start")+(n("descending")==1?-n("count"):n("count"))}; {(n("descending")==1?"--i":"++i")}) {{"),"        cout << i << \" \";","    }"),
            "for-after-v1"=>Lines(F($"    int i = {n("start")};"),"",F($"    for (; i < {n("start")+n("count")}; ++i) {{"),"    }","","    cout << i;"),
            "for-accumulate-v1"=>Lines(F($"    int total = {n("initial")};"),"",F($"    for (int i = {n("start")}; i < {n("start")+n("count")}; ++i) {{"),"        total = total + i;","    }","","    cout << total;"),
            "sequential-branches-v1"=>Lines(F($"    int x = {n("seed")};"),F($"    int y = {n("initial")};"),"",F($"    if (x < {n("threshold")}) {{"),F($"        x = x + {n("step")};"),"    } else {","        x = x - 1;","    }","",
                F($"    if (x >= {n("threshold")}) {{"),"        y = y + x;","    } else {","        y = y - x;","    }","","    cout << x << \" \" << y;"),
            "array-branch-total-v1"=>Lines("    int values[3] = {"+array+"};",F($"    int total = {n("initial")};"),"","    for (int i = 0; i < 3; ++i) {",F($"        if (values[i] < {n("threshold")}) {{"),"            total = total + values[i];","        } else {","            total = total - 1;","        }","    }","","    cout << total;"),
            "array-direct-v1"=>Lines("    int values[5] = {"+array+"};","",F($"    cout << values[{n("index")}];")),
            "array-index-v1"=>Lines("    int values[5] = {"+array+"};",F($"    int i = {n("base")};"),"","    cout << values[i + 1];"),
            "array-copy-v1"=>Lines("    int values[5] = {"+array+"};",F($"    int i = {n("index")};"),"    int copy = values[i];","",F($"    i = {n("next")};"),"    cout << copy << \" \" << values[i];"),
            _=>throw new BattleQuestionUnavailableException()
        };
        return "#include <iostream>\nusing namespace std;\n\nint main() {\n"+body+"\n\n    return 0;\n}\n";
    }
}
