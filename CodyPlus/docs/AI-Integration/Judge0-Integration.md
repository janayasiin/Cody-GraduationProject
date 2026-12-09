# Judge0 C++ execution

This describes the Judge0-compatible client, not a guarantee that every compatible host has identical limits. OnlineCompiler.io is the owner-confirmed deployed provider; Judge0 CE remains the checked-in default. Provider switching is manual. See the [reviewed switch procedure](../ENGINEERING_EVIDENCE.md#manual-execution-provider-switch).

The BLL uses a typed `HttpClient` with Judge0's submission API. It posts Base64-encoded source and stdin, then polls the returned submission token. The server selects `LanguageId`; the frontend cannot supply a language, compiler option, command-line argument, CPU limit, memory limit, or Judge0 token.

The documented safe defaults are 2 seconds CPU time, 1 second extra CPU time, 128 MiB memory, a 45-second provider request deadline, a 500 ms poll interval, at most 40 polls, source up to 20,000 characters, stdin up to 4,000 characters, and output/compile-output caps of 8,000/4,000 characters. Evaluation has a 90-second overall deadline and accepts at most 20 test cases. These are configurable under `CodingChallenges:Judge0`; deployment should tune them to the provider's quota and classroom needs.

`POST /api/coding-challenges/activities/{activityId}/run` executes the submitted source with the caller's optional stdin. It returns stdout, stderr, compiler output, execution time, memory, and a status, but never completes an activity. Compilation/runtime/timeout outcomes are ordinary `200` code-run results. Provider failures return a generic 503.

`POST /api/coding-challenges/activities/{activityId}/evaluate` executes each server-held test input. Stdout comparison normalizes CRLF/CR to LF and trims trailing whitespace at the end of the complete output. Any compile/runtime/timeout/nonmatching or truncated-output result returns `Rejected`; it does not identify which case failed. A matching truncated prefix is never sufficient. After execution passes, enabled mandatory structural checks must also pass before the existing progress service is called. An inconclusive mandatory check returns 422 `StructuralInconclusive`, without progress or XP. Run retains bounded output previews and never grades them for completion.

Do not expose the execution API key or submission token to the frontend. `CodingChallenges:Judge0:ApiKey` and `CodingChallenges:Judge0:ApiKeyHeaderName` are server-only settings. The default header is `X-Auth-Token`; update it only for the selected reviewed host.

## Configuration examples

Safe values are checked in under `CodingChallenges:Judge0`. Put an API key, if required, in User Secrets or a hosting secret store:

```powershell
dotnet user-secrets set "CodingChallenges:Judge0:ApiKey" "<provider key>" --project CodyPlus.PL
```

`BaseUrl` must be HTTPS. The configured language ID must be an active C++ language on your Judge0 instance. The sample setting 54 is C++ (GCC 9.2.0) on Judge0 CE; verify it with that host's `GET /languages/` before deployment.

## Operational notes

- Judge0 executes untrusted source code. Use a maintained, isolated Judge0 service with its sandbox and quotas enabled; do not run student code inside the CodyPlus process.
- Never log source code, stdin, outputs, API keys, or provider tokens.
- `GET` challenge and all action responses use `Cache-Control: no-store`.
- C++ runtime output is capped in the API response. Large or malformed provider responses fail safely.
- Mock `IJudge0Client` in business tests and mock HTTP responses when testing the typed client. Do not require real provider keys for tests.
- Default HTTP factory loggers are removed for this execution client in both registration paths; sanitized custom diagnostics remain. This does not certify host/provider/tracing logs.
- OnlineCompiler.io's reviewed compatibility run passed ten bounded cases. Its reported 512 MiB memory setting and wall-time behavior must not be interpreted as identical to CE CPU-time enforcement. Short curriculum programs passed that run; limits and availability remain external dependencies.
- Concurrent first Evaluates can spend quota more than once even though completion and XP persist only once. No execution cache/gate or automatic provider fallback is implemented.

The request/polling contract follows [Judge0 CE API documentation](https://ce.judge0.com/docs).
