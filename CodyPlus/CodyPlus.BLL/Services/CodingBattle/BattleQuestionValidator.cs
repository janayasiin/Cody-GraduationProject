using CodyPlus.BLL.Services.CodingChallenges;
using CodyPlus.DAL.DTOs.CodingBattle;
using Microsoft.Extensions.Options;
namespace CodyPlus.BLL.Services.CodingBattle;

public sealed class BattleProviderLimits(BattleQuestionOptions options) : IDisposable
{
    public SemaphoreSlim Gemini { get; } = new(1);
    public SemaphoreSlim Judge0 { get; } = new(Math.Clamp(options.Judge0Concurrency,1,2));
    public void Dispose() { Gemini.Dispose(); Judge0.Dispose(); }
}
public sealed class BattleQuestionValidator(BattleTemplateCatalog catalog, BattleQuestionOptions options,
    IJudge0Client judge, IOptions<Judge0Options> judgeOptions, BattleProviderLimits limits)
{
    public async Task<BattleVerifiedQuestion?> ValidateAsync(BattleQuestionCandidate candidate, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!options.IsValid || judgeOptions.Value.MaxOutputCharacters<=options.Questions.MaxOutputCharacters
            || !TryOffline(catalog,options,candidate,out var rendered) || rendered.SourceCode.Length>judgeOptions.Value.MaxSourceCodeCharacters)return null;
        await limits.Judge0.WaitAsync(token);
        try
        {
            var execution=await judge.ExecuteAsync(rendered.SourceCode,"",token);
            token.ThrowIfCancellationRequested();
            if(execution.Status!=Judge0ExecutionStatus.Accepted || execution.Stdout is null
                || execution.Stdout.Length>options.Questions.MaxOutputCharacters || !string.IsNullOrEmpty(execution.Stderr)
                || BattleQuestionJson.Normalize(execution.Stdout)!=BattleQuestionJson.Normalize(rendered.ExpectedOutput))return null;
            var matching=candidate.Choices.Select((c,i)=>(c,i)).Where(c=>BattleQuestionJson.Normalize(c.c)==BattleQuestionJson.Normalize(execution.Stdout)).ToArray();
            return matching.Length==1
                ? new(rendered,Array.AsReadOnly(candidate.Choices.ToArray()),matching[0].i):null;
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){throw;}
        catch(Exception){return null;}
        finally{limits.Judge0.Release();}
    }
    public static bool TryOffline(BattleTemplateCatalog catalog,BattleQuestionOptions options,BattleQuestionCandidate candidate,
        out BattleRenderedQuestion rendered)
    {
        rendered=null!;
        if(!options.IsValid || candidate is null || string.IsNullOrWhiteSpace(candidate.Prompt) || candidate.Prompt.Length>options.Questions.MaxPromptCharacters
            || candidate.Choices is null || candidate.Choices.Count!=4
            || candidate.Choices.Any(c=>string.IsNullOrEmpty(c)||c.Length>options.Questions.MaxChoiceCharacters
                || c.Any(ch=>char.IsControl(ch)&&ch is not ('\n' or '\r' or '\t')))
            || candidate.Choices.Select(BattleQuestionJson.Normalize).Distinct(StringComparer.Ordinal).Count()!=4
            || !catalog.TryRender(candidate,options,out rendered)
            || BattleDifficultyPolicy.Level(candidate.TemplateId) is not { } level
            || !BattleDifficultyPolicy.Matches(candidate,level))return false;
        var output=BattleQuestionJson.Normalize(rendered.ExpectedOutput);
        return candidate.Choices.Count(c=>BattleQuestionJson.Normalize(c)==output)==1;
    }
    // Internal diagnostics contain no values, source, choices or answer indices.
    public static string RejectionReason(BattleTemplateCatalog catalog,BattleQuestionOptions options,BattleQuestionCandidate candidate)
    {
        if (!options.IsValid) return "CONFIGURATION_INVALID";
        if (candidate is null) return "CANDIDATE_MISSING";
        if (string.IsNullOrWhiteSpace(candidate.Prompt)) return "PROMPT_EMPTY";
        if (candidate.Prompt.Length>options.Questions.MaxPromptCharacters) return "PROMPT_TOO_LONG";
        if (candidate.Choices is null || candidate.Choices.Count!=4) return "CHOICE_COUNT";
        if (candidate.Choices.Any(string.IsNullOrEmpty)) return "CHOICE_EMPTY";
        if (candidate.Choices.Any(c=>c.Length>options.Questions.MaxChoiceCharacters)) return "CHOICE_TOO_LONG";
        if (candidate.Choices.Any(c=>c.Any(ch=>char.IsControl(ch)&&ch is not ('\n' or '\r' or '\t')))) return "CHOICE_CONTROL_CHARACTER";
        if (candidate.Choices.Select(BattleQuestionJson.Normalize).Distinct(StringComparer.Ordinal).Count()!=4) return "CHOICE_NORMALIZED_DUPLICATE";
        var template=catalog.Templates.SingleOrDefault(t=>t.Id==candidate.TemplateId);
        if (template is null) return "TEMPLATE_UNKNOWN";
        if (candidate.Parameters.ValueKind!=System.Text.Json.JsonValueKind.Object
            || !BattleQuestionJson.Keys(candidate.Parameters,template.Parameters.Keys.ToArray())) return "PARAMETER_KEYS";
        foreach(var (name,spec) in template.Parameters)
        {
            var value=candidate.Parameters.GetProperty(name);
            if(spec.Values is not null)
            {
                if(value.ValueKind!=System.Text.Json.JsonValueKind.String) return "PARAMETER_TYPE";
                if(!spec.Values.Contains(value.GetString()!,StringComparer.Ordinal)) return "PARAMETER_ENUM";
            }
            else
            {
                if(value.ValueKind!=System.Text.Json.JsonValueKind.Number) return "PARAMETER_TYPE";
                if(!value.TryGetInt32(out var number)) return "PARAMETER_INTEGER_LITERAL";
                if(number<spec.Minimum||number>spec.Maximum) return "PARAMETER_RANGE";
            }
        }
        if (!catalog.TryRender(candidate,options,out var rendered)) return "PARAMETERS_OR_RENDER_LIMIT";
        if (BattleDifficultyPolicy.Level(candidate.TemplateId) is not { } level
            || !BattleDifficultyPolicy.Matches(candidate,level)) return "DIFFICULTY_PROFILE";
        var output=BattleQuestionJson.Normalize(rendered.ExpectedOutput);
        if (candidate.Choices.Count(c=>BattleQuestionJson.Normalize(c)==output)!=1) return "EXPECTED_OUTPUT_NOT_IN_CHOICES";
        return "ACCEPTED";
    }
    public static BattlePreparedQuestion Freeze(BattleVerifiedQuestion question, IBattleRandom random)
    {
        var order=Enumerable.Range(0,4).ToArray();
        for(var i=3;i>0;i--){var j=random.Next(i+1);(order[i],order[j])=(order[j],order[i]);}
        var choices=Array.AsReadOnly(order.Select((old,index)=>new BattleChoiceDto("c"+(index+1),question.Choices[old])).ToArray());
        return new(Guid.NewGuid().ToString("N"),question.Rendered.Concept,BattleTemplateCatalog.Prompt,question.Rendered.SourceCode,
            choices,"c"+(Array.IndexOf(order,question.CorrectIndex)+1),question.Rendered.Explanation);
    }
}
