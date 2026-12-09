using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
namespace CodyPlus.BLL.Services.CodingBattle;

public sealed class BattleFallbackBank
{
    public const string IntegrityHash = "BAAF8A306CB1180118656080623D83FA29FD6A3CB3D8F08A8936F7E512888D98";
    public IReadOnlyList<BattleVerifiedQuestion> Questions {get;}=[];
    public bool IsValid {get;}
    public BattleFallbackBank(BattleTemplateCatalog catalog,BattleQuestionOptions options)
        :this(catalog,options,BattleTemplateCatalog.ReadResource("fallback-questions.json"),true){}
    public BattleFallbackBank(BattleTemplateCatalog catalog,BattleQuestionOptions options,string json,bool requireIntegrity)
    {
        try
        {
            // Git may check reviewed JSON out with CRLF. Verify the same text with canonical resource line endings.
            var canonical=json.Replace("\r\n","\n",StringComparison.Ordinal);
            if(!options.IsValid || (requireIntegrity&&!string.Equals(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))),IntegrityHash,StringComparison.Ordinal)))
                return;
            using var doc=JsonDocument.Parse(json,new JsonDocumentOptions{MaxDepth=16});var root=doc.RootElement;
            if(!BattleQuestionJson.Keys(root,"version","liveJudge0Verified","questions") || root.GetProperty("version").GetInt32()!=1
                || !root.GetProperty("liveJudge0Verified").GetBoolean())return;
            var list=new List<BattleVerifiedQuestion>();
            foreach(var entry in root.GetProperty("questions").EnumerateArray())
            {
                // Preserve the immutable reviewed resource format, but never use its historical key as authority.
                if(!BattleQuestionJson.Keys(entry,"candidate","expectedOutput"))return;
                var legacy=entry.GetProperty("candidate");
                if(!BattleQuestionJson.Keys(legacy,"templateId","parameters","prompt","choices","proposedCorrectIndex")
                    || !legacy.GetProperty("proposedCorrectIndex").TryGetInt32(out var reviewedIndex))return;
                var data=JsonSerializer.SerializeToElement(new{templateId=legacy.GetProperty("templateId"),parameters=legacy.GetProperty("parameters"),
                    prompt=legacy.GetProperty("prompt"),choices=legacy.GetProperty("choices")});
                if(!BattleQuestionJson.TryCandidate(data,out var candidate)
                    || !BattleQuestionValidator.TryOffline(catalog,options,candidate,out var rendered)
                    || BattleDifficultyPolicy.Level(candidate.TemplateId) is not { } level
                    || !BattleDifficultyPolicy.Matches(candidate,level)
                    || entry.GetProperty("expectedOutput").GetString()!=rendered.ExpectedOutput)return;
                var derivedIndex=Array.FindIndex(candidate.Choices.ToArray(),c=>BattleQuestionJson.Normalize(c)==BattleQuestionJson.Normalize(rendered.ExpectedOutput));
                if(derivedIndex!=reviewedIndex)return;
                list.Add(new(rendered,Array.AsReadOnly(candidate.Choices.ToArray()),derivedIndex));
            }
            if(list.Count<Math.Max(13,options.MinimumFallbackQuestions) || list.Select(q=>q.Rendered.Fingerprint).Distinct().Count()!=list.Count
                || Enum.GetValues<BattleDifficulty>().Any(level=>list.Where(q=>BattleDifficultyPolicy.Level(q.Rendered.TemplateId)==level).Select(q=>q.Rendered.TemplateId).Distinct().Count()<2)
                || BattleTemplateCatalog.Concepts.Any(c=>list.Where(q=>q.Rendered.Concept==c).Select(q=>q.Rendered.TemplateId).Distinct().Count()<2))return;
            Questions=list.AsReadOnly();IsValid=true;
        }
        catch(Exception){IsValid=false;}
    }
}
