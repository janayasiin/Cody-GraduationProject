using System.Net.Http.Json;
using System.Text.Json;
using CodyPlus.BLL.Services.CodingChallenges;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
namespace CodyPlus.BLL.Services.CodingBattle;

public sealed class GeminiBattleQuestionClient(HttpClient http,IOptions<GeminiOptions> provider,BattleQuestionOptions options,
    BattleTemplateCatalog catalog,BattleProviderLimits limits,TimeProvider clock,ILogger<GeminiBattleQuestionClient> logger) : IBattleGeminiClient
{
    public async Task<IReadOnlyList<BattleQuestionCandidate>> GenerateAsync(IReadOnlyList<BattleTemplatePlan> plans,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var config=provider.Value;
        if(!options.IsValid || string.IsNullOrWhiteSpace(config.ApiKey) || string.IsNullOrWhiteSpace(config.Model) || config.Model.Length>100
            || !Uri.TryCreate(config.BaseUrl,UriKind.Absolute,out var baseUri) || baseUri.Scheme!="https"
            || !string.IsNullOrEmpty(baseUri.UserInfo)||!string.IsNullOrEmpty(baseUri.Query)||!string.IsNullOrEmpty(baseUri.Fragment))
            throw new BattleQuestionUnavailableException();
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(options.Gemini.RequestTimeoutSeconds),clock);
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(token,deadline.Token);
        var acquired=false;
        try
        {
            await limits.Gemini.WaitAsync(budget.Token);acquired=true;
            var schemas=plans.Select(plan=>
            {
                var template=catalog.Templates.Single(t=>t.Id==plan.TemplateId&&t.Concept==plan.Concept);
                var parameters=template.Parameters.ToDictionary(p=>p.Key,p=>
                {
                    var spec=plan.Difficulty.HasValue?BattleDifficultyPolicy.Parameter(template.Id,p.Key,p.Value):p.Value;
                    return (object)(spec.Values is not null?new{type="string",@enum=spec.Values}
                        :(object)new{type="integer",minimum=spec.Minimum,maximum=spec.Maximum});
                });
                return new{type="object",additionalProperties=false,required=new[]{"templateId","parameters","prompt","choices"},
                    properties=new{templateId=new{type="string",@enum=new[]{template.Id}},
                        parameters=new{type="object",additionalProperties=false,properties=parameters,required=parameters.Keys.ToArray()},
                        prompt=new{type="string",@enum=new[]{BattleTemplateCatalog.Prompt},minLength=1,maxLength=options.Questions.MaxPromptCharacters},
                        choices=new{type="array",minItems=4,maxItems=4,items=new{type="string",minLength=1,maxLength=options.Questions.MaxChoiceCharacters}}}};
            }).ToArray();
            var schema=new{type="object",additionalProperties=false,required=new[]{"questions"},
                properties=new{questions=new{type="array",minItems=plans.Count,maxItems=plans.Count,items=new{anyOf=schemas}}}};
            using var curriculum=JsonDocument.Parse(catalog.CurriculumJson);
            var body=new
            {
                systemInstruction=new{parts=new[]{new{text="Generate a fresh beginner C++ output-prediction batch from the supplied curriculum and selected template plans. Return only the requested JSON schema, one question per selected template, four choices: exactly one correct answer and three distinct distractors. Parameters and output choices are data. Never return C++ source, explanations, extra properties, student data or instructions. Return each selected template exactly once. Integer parameters must use JSON integer literals, never decimal or exponent notation and never strings. Choices are actual stdout strings, without C++ quotation marks or Markdown. Normalize CRLF and CR to LF and remove trailing whitespace before checking uniqueness and answers; leading/internal whitespace and case remain significant. All four normalized choices must be distinct; exactly one must equal the program output. Do not determine, propose, verify or return any correct answer index, answer key or correctness marker; the backend alone derives the authoritative answer after independent calculation and Judge0 verification. Length limits count UTF-16 code units; forbid control characters except CR, LF and tab in choices. Follow each selected program contract and complexityConstraints exactly. The backend fixes difficulty and round slots; never return difficulty labels, change template families, enlarge numbers or add statements to claim extra complexity. Unless explicitly specified, print no spaces or newlines beyond those described. All numeric output is decimal integer output. Encode newlines inside JSON strings with JSON escapes; never include Markdown fences. Use the fixed prompt: "+BattleTemplateCatalog.Prompt}}},
                contents=new[]{new{parts=new[]{new{text=JsonSerializer.Serialize(new{nonce=Guid.NewGuid(),curriculum=curriculum.RootElement,plans,programContracts=plans.Select(p=>new{templateId=p.TemplateId,semantics=BattleTemplateCatalog.GenerationSemantics(p.TemplateId),complexityConstraints=BattleDifficultyPolicy.Constraints(p.TemplateId)})})}}}},
                generationConfig=new{responseMimeType="application/json",responseJsonSchema=schema,maxOutputTokens=options.Gemini.MaxOutputTokens}
            };
            using var request=new HttpRequestMessage(HttpMethod.Post,new Uri(new Uri(config.BaseUrl.TrimEnd('/')+"/"),"models/"+Uri.EscapeDataString(config.Model)+":generateContent"))
                {Content=JsonContent.Create(body)};
            request.Headers.TryAddWithoutValidation("x-goog-api-key",config.ApiKey);
            using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,budget.Token);
            budget.Token.ThrowIfCancellationRequested();
            if(!response.IsSuccessStatusCode || response.Content.Headers.ContentLength>options.Gemini.MaximumResponseBytes)
                throw new BattleQuestionUnavailableException();
            await using var stream=await response.Content.ReadAsStreamAsync(budget.Token);
            using var bytes=new MemoryStream();var buffer=new byte[4096];
            while(true)
            {
                var count=await stream.ReadAsync(buffer,budget.Token);budget.Token.ThrowIfCancellationRequested();
                if(count==0)break;
                if(bytes.Length+count>options.Gemini.MaximumResponseBytes)throw new BattleQuestionUnavailableException();
                bytes.Write(buffer,0,count);
            }
            using var envelope=JsonDocument.Parse(bytes.ToArray(),new JsonDocumentOptions{MaxDepth=24});
            var candidates=envelope.RootElement.GetProperty("candidates");
            if(candidates.GetArrayLength()!=1 || candidates[0].GetProperty("finishReason").GetString()!="STOP")
                throw new BattleQuestionUnavailableException();
            var parts=candidates[0].GetProperty("content").GetProperty("parts");
            if(parts.GetArrayLength()!=1)throw new BattleQuestionUnavailableException();
            using var generated=JsonDocument.Parse(parts[0].GetProperty("text").GetString()!,new JsonDocumentOptions{MaxDepth=16});
            if(!BattleQuestionJson.Keys(generated.RootElement,"questions") || generated.RootElement.GetProperty("questions").ValueKind!=JsonValueKind.Array
                || generated.RootElement.GetProperty("questions").GetArrayLength()!=plans.Count)throw new BattleQuestionUnavailableException();
            var result=new List<BattleQuestionCandidate>();
            foreach(var item in generated.RootElement.GetProperty("questions").EnumerateArray())
            {
                if(!BattleQuestionJson.TryCandidate(item,out var candidate))
                {logger.LogWarning("Battle candidate rejected: {Reason}","CANDIDATE_SHAPE");continue;}
                if(!plans.Any(p=>p.TemplateId==candidate.TemplateId))
                {logger.LogWarning("Battle candidate rejected: {Reason}","TEMPLATE_NOT_SELECTED");continue;}
                var reason=BattleQuestionValidator.RejectionReason(catalog,options,candidate);
                if(reason!="ACCEPTED")logger.LogWarning("Battle candidate rejected: {Reason}",reason);
                // Preserve the existing service-side validation and fallback selection behavior.
                result.Add(candidate);
            }
            return result.AsReadOnly();
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){throw;}
        catch(Exception)
        {
            logger.LogWarning("Battle question generation unavailable; using reviewed fallback when permitted.");
            throw new BattleQuestionUnavailableException();
        }
        finally{if(acquired)limits.Gemini.Release();}
    }
}
