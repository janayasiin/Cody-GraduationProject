# Coding Challenge and AI Integration

CodyPlus provides four authenticated Coding Challenge operations: retrieve the current challenge, run code with custom input, evaluate against server-owned test cases, and request a short learning hint. The React frontend owns the editor and interaction flow; the backend owns challenge content, execution limits, evaluation, and completion.

No actual challenge questions or test cases are included in this repository. The content team will provide them later through the guarded CLI importer.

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

The evaluator submits source code with server-held test inputs to Judge0 and compares normalized stdout. It never returns test inputs, expected outputs, per-test outcomes, or reference solutions. Completion is written only after every configured case passes, using the existing unique `(UserId, ActivityId)` progress record. XP stays derived from `Activity.XpReward` (25 for a Coding Challenge).

The run/evaluate/hint quotas are keyed by the socket peer IP, not caller-supplied forwarding headers. If hosted behind a reverse proxy, verify whether the host exposes each client's socket address. If all requests arrive with one proxy address, a trusted-proxy configuration and trusted-forwarder list would be needed before relying on per-IP quotas; do not trust arbitrary `X-Forwarded-For` values.

Gemini receives only the topic, problem statement, and student's current code. Hidden tests and expected outputs are not sent. The prompt asks for one short, age-appropriate Arabic hint, not a solution. Prompts cannot guarantee a generative model will never reveal a solution, so responses containing common C++ code markers or code fences are replaced with a generic hint. This heuristic is defense-in-depth, not a formal guarantee.

See [Architecture](Architecture.md), [Judge0 Integration](Judge0-Integration.md), [Gemini Hint](Gemini-AI-Hint.md), and [API Examples](API-Examples.md).
