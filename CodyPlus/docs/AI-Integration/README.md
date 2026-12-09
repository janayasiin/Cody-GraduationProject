# Coding Challenge and AI Integration

CodyPlus provides five authenticated Coding Challenge operations: retrieve the current challenge, run code with custom input, evaluate against server-owned test cases, request a short learning hint, and retrieve saved hint history. The frontend owns the editor and interaction flow; the backend owns challenge content, execution limits, evaluation, and completion.

Reviewed Stage 1–5 content is included under `content/stage1-coding-challenge.json` through `content/stage5-coding-challenge.json`, relative to the solution directory. A fresh database requires a deliberate guarded import after migrations and catalog provisioning; normal startup does not import it. See [local setup](../ARCHITECTURE.md#local-setup). Hidden-case protection describes API responses, not secrecy of source-controlled educational fixtures.

## Configuration

Safe defaults are in `CodyPlus.PL/appsettings.json`. Set credentials only in .NET User Secrets during development or deployment secrets/environment variables in hosted environments. Never commit API keys.

```powershell
dotnet user-secrets set "CodingChallenges:Judge0:ApiKey" "<Judge0 key, if required>" --project CodyPlus.PL
dotnet user-secrets set "CodingChallenges:Gemini:ApiKey" "<Gemini API key>" --project CodyPlus.PL
```

Production environment-variable names use double underscores, for example `CodingChallenges__Gemini__ApiKey` and `CodingChallenges__Judge0__ApiKey`. Judge0's API key is optional for providers that do not require one. Gemini hints return a generic 503 when the Gemini key is not configured; the rest of the API can start without it.

Review the provider's current language list and configure `CodingChallenges:Judge0:LanguageId` for the selected C++ compiler. The checked-in default is Judge0 CE language 54, C++ GCC 9.2.0; providers can use different IDs.

## API and security

All routes require a CodyPlus Bearer access token. The authenticated JWT `sub` determines the user. The challenge must be unlocked before any route calls a provider. Rate limits are per socket peer IP: 60 run, 30 evaluate, and 30 hint requests per minute by default. Forwarded-IP headers are not trusted by these policies.

The evaluator submits source code with server-held test inputs to the configured Judge0-compatible service and compares normalized stdout. Truncated stdout is rejected rather than grading its preview. Evaluate never returns test inputs, expected outputs, per-test outcomes, or reference solutions; GET may return configured public inputs. Completion is written only after every configured case and any mandatory structural check passes, using the existing unique `(UserId, ActivityId)` progress record. XP stays derived from `Activity.XpReward` (25 for a Coding Challenge).

Stage 2 uses `CodingChallenges:AdvisoryValidation:MandatoryEnabled`; Stages 3–5 use their own `Stage3MandatoryEnabled`, `Stage4MandatoryEnabled` and `Stage5MandatoryEnabled` flags. The global-looking Stage 2 flag does not enable every stage. See [current structural settings](Stage2-Mandatory-Validation-Proposal.md#current-stage-2-5-configuration). An inconclusive mandatory check returns HTTP 422 `StructuralInconclusive` without completion. These recognizers are not a full C++ parser.

## Provider selection and verification

The client supports a reviewed Judge0-compatible submission/polling contract. OnlineCompiler.io is the owner-confirmed active deployed execution service; the repository default remains Judge0 CE. Switching is manual, not automatic failover. Review authentication, C++ language ID, memory/time semantics and quotas before switching. See [execution configuration](Judge0-Integration.md) and the [manual switch procedure](../ENGINEERING_EVIDENCE.md#manual-execution-provider-switch).

Gemini API integration supplies hints and also supports the separate [Battle preparation pipeline](../CODING_BATTLE.md). It is not AI model development. Both workflows use `CodingChallenges:Gemini`; the dedicated Battle signing key is unrelated to that provider credential. Recorded offline checks use mocks; historical live verification does not establish current provider availability or unlimited capacity.

The run/evaluate/hint quotas are keyed by the socket peer IP, not caller-supplied forwarding headers. If hosted behind a reverse proxy, verify whether the host exposes each client's socket address. If all requests arrive with one proxy address, a trusted-proxy configuration and trusted-forwarder list would be needed before relying on per-IP quotas; do not trust arbitrary `X-Forwarded-For` values.

Gemini receives only the topic, problem statement, and student's current code. Hidden tests and expected outputs are not sent. The prompt asks for one short, age-appropriate Arabic hint, not a solution. Prompts cannot guarantee a generative model will never reveal a solution, so responses containing common C++ code markers or code fences are replaced with a generic hint. This heuristic is defense-in-depth, not a formal guarantee.

See [Architecture](Architecture.md), [Judge0 Integration](Judge0-Integration.md), [Gemini Hint](Gemini-AI-Hint.md), and [API Examples](API-Examples.md).
