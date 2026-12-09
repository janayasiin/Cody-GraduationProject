using CodyPlus.BLL.Services.CodingChallenges;
using Microsoft.Extensions.Options;
namespace CodyPlus.BLL.Services.CodingBattle;

public sealed class BattleQuestionAvailability(BattleTemplateCatalog catalog,BattleFallbackBank bank,BattleQuestionOptions options,
    IOptions<Judge0Options> judge):IBattleAvailability
{
    public bool IsAvailable=>options.IsValid&&catalog.IsValid&&bank.IsValid&&judge.Value.LanguageId>0
        &&judge.Value.MaxOutputCharacters>options.Questions.MaxOutputCharacters&&judge.Value.MaxSourceCodeCharacters>=options.Questions.MaxSourceCodeCharacters;
}
public sealed class BattleQuestionService(BattleTemplateCatalog catalog,BattleFallbackBank bank,BattleQuestionOptions options,
    IBattleGeminiClient gemini,BattleQuestionValidator validator,IBattleRandom random,IBattleAvailability availability):IBattleQuestionPreparer,IBattleFallbackPreparer
{
    public IReadOnlyList<BattleTemplatePlan> SelectPlans(int count)
    {
        EnsureAvailable(count);
        var plans=new List<BattleTemplatePlan>();var used=new HashSet<string>(StringComparer.Ordinal);
        for(var slot=1;slot<=count;slot++)
        {
            var level=(BattleDifficulty)slot;
            var pool=catalog.Templates.Where(t=>BattleDifficultyPolicy.Level(t.Id)==level).ToArray();
            var concepts=pool.Select(t=>t.Concept).Distinct().ToArray();
            var fresh=concepts.Where(c=>!used.Contains(c)).ToArray();
            if(fresh.Length>0)concepts=fresh;
            var concept=concepts[random.Next(concepts.Length)];used.Add(concept);
            var families=pool.Where(t=>t.Concept==concept).ToArray();
            plans.Add(new(concept,families[random.Next(families.Length)].Id,level));
        }
        return plans.AsReadOnly();
    }
    private void EnsureAvailable(int count)
    {if(count is <1 or >5 || !availability.IsAvailable)throw new BattleQuestionUnavailableException();}

    // Prove a complete deduplicated escape path before spending any provider quota.
    private IReadOnlyList<BattleVerifiedQuestion> ReserveFallbacks(int count,CancellationToken token)
    {
        EnsureAvailable(count);
        var pools=Enumerable.Range(1,count).Select(n=>bank.Questions.Where(q=>BattleDifficultyPolicy.Level(q.Rendered.TemplateId)==(BattleDifficulty)n).ToArray()).ToArray();
        foreach(var pool in pools)
            for(var i=pool.Length-1;i>0;i--){var j=random.Next(i+1);(pool[i],pool[j])=(pool[j],pool[i]);}
        var chosen=new List<BattleVerifiedQuestion>();
        bool Search(int slot)
        {
            token.ThrowIfCancellationRequested();
            if(slot==count)return true;
            foreach(var q in pools[slot].OrderBy(q=>chosen.Any(p=>p.Rendered.Concept==q.Rendered.Concept)))
            {
                chosen.Add(q);
                if(BattleDifficultyPolicy.Distinct(chosen)&&Search(slot+1))return true;
                chosen.RemoveAt(chosen.Count-1);
            }
            return false;
        }
        if(!Search(0))throw new BattleQuestionUnavailableException();
        return chosen.AsReadOnly();
    }
    public async Task<IReadOnlyList<BattlePreparedQuestion>> PrepareAsync(BattlePreparationRequest request,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var fallbacks=ReserveFallbacks(request.RoundCount,token);
        var plans=SelectPlans(request.RoundCount);
        IReadOnlyList<BattleQuestionCandidate> candidates;
        try{candidates=await gemini.GenerateAsync(plans,token);}
        catch(OperationCanceledException) when(token.IsCancellationRequested){throw;}
        catch(Exception){candidates=[];}
        token.ThrowIfCancellationRequested();
        // Slots never compact. At most one locally valid candidate per selected family reaches Judge0.
        var selected=plans.Select(plan=>candidates.FirstOrDefault(candidate=>candidate.TemplateId==plan.TemplateId
            &&BattleQuestionValidator.TryOffline(catalog,options,candidate,out _)
            &&BattleDifficultyPolicy.Matches(candidate,plan.Difficulty!.Value))).ToArray();
        var verified=await Task.WhenAll(selected.Select(c=>c is null?Task.FromResult<BattleVerifiedQuestion?>(null):validator.ValidateAsync(c,token)));
        token.ThrowIfCancellationRequested();
        // Prefer the most AI successes, preserving code/family/choice-set uniqueness. At most32
        // combinations; the all-fallback combination is already known to be valid.
        foreach(var mask in Enumerable.Range(0,1<<plans.Count).OrderByDescending(m=>System.Numerics.BitOperations.PopCount((uint)m)))
        {
            token.ThrowIfCancellationRequested();
            if(Enumerable.Range(0,plans.Count).Any(i=>(mask&(1<<i))!=0&&verified[i] is null))continue;
            var batch=Enumerable.Range(0,plans.Count).Select(i=>(mask&(1<<i))!=0?verified[i]!:fallbacks[i]).ToArray();
            if(BattleDifficultyPolicy.Distinct(batch))return Array.AsReadOnly(batch.Select(q=>BattleQuestionValidator.Freeze(q,random)).ToArray());
        }
        throw new BattleQuestionUnavailableException();
    }
    public Task<IReadOnlyList<BattlePreparedQuestion>> PrepareFallbackAsync(BattlePreparationRequest request,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<BattlePreparedQuestion>>(Array.AsReadOnly(ReserveFallbacks(request.RoundCount,token)
            .Select(q=>BattleQuestionValidator.Freeze(q,random)).ToArray()));
    }
}
