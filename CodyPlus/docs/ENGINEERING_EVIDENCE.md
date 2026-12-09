# Engineering evidence

[Project overview](../../README.md) · [Architecture](ARCHITECTURE.md) · [Security](SECURITY.md) · [Battle](CODING_BATTLE.md)

This is a sanitized summary of recorded verification, not a publication of private logs or a production-capacity claim. The implementation reference is commit `56a33057086face35c278cc14ea787c2d31e4118`. The underlying measurements were recorded on 7 December 2026; C++ compilation evidence was recorded on 6 December. No new tests are implied by this documentation.

## Evidence categories

| Category | What it establishes | What it does not establish |
|---|---|---|
| Source review | Implemented control flow, contracts and safeguards | Exhaustive runtime correctness |
| Isolated SQLite checks | Local business/HTTP behavior and deterministic fault scenarios | SQL Server locking/translation guarantees |
| Isolated SQL Server LocalDB checks | SQL Server persistence, migrations and targeted concurrency behavior | Hosting permissions, remote latency or production capacity |
| Mocked-provider checks | Application handling of controlled success, errors and delays | Real AI latency, quotas, output variety or service availability |
| Bounded live-provider verification | Specific reviewed requests compiled/executed or generated successfully | Ongoing provider health or every parameter combination |
| Deployment/manual verification | Successful release synchronization, basic availability and owner-confirmed platform checks | Comprehensive browser interoperability, penetration testing or sustained load |

## Recorded regression checks

Counts below are recorded PASS assertions/checks, **not unique independent test-case counts**. Repeated iterations and coverage overlap must not be summed into a marketing total.

| Area | Recorded result |
|---|---:|
| Identity/authentication HTTPS suite | 200 |
| SQL Server refresh/logout concurrency | 62 |
| JWT ownership | 57 |
| Admin student management | 66 |
| Account management | 44 |
| Admin OpenAPI | 50 |
| Student Progress/Quiz | 152 |
| Achievements | 88 |
| Certificates | 57 |
| Coding Challenge regression | 990, including 215 focused stdout-bound assertions |
| Authentication input bounds | 42 |
| Execution-client factory logging | 273 |
| Battle Hub | 305 |
| Battle dedicated token | 161 |
| Battle authentication | 193 |
| Battle core | 637 |
| Battle comprehensive release | 955 |

The final published application assemblies were also used for focused output-bound, authentication-bound, logging and existing authentication checks. Those checks passed. Actual isolated Production startup preserved HTTP 413, normal validation/authorization outcomes and fail-safe Battle key validation. These focused release checks did not contact live providers.

### Confirmed corrections

- **Stdout grading:** an expected prefix followed by discarded output could previously appear correct. Execution now carries internal truncation metadata and Evaluate rejects truncated stdout; Run remains a bounded preview. Coverage includes valid Stage 1–5 solutions, wrong output and truncation boundaries.
- **Authentication input bounds:** name/email/password limits and a 16 KiB auth body limit were added without a migration or password-policy change. The global exception handler now preserves HTTP 413. The regression fixture includes the real exception handler rather than relying on a simplified pipeline.
- **Execution-token logging:** default HTTP factory loggers were removed from both execution-client registration paths only. Captured factory logs/scopes/exceptions did not contain the sensitive fixture execution values. Custom sanitized diagnostics and unrelated-client logging remain.

## Comparable local workload

The final run reused the original external measurement harness and request mix. Environment: .NET 10.0.12, x86, Windows, eight logical processors, server GC, loopback HTTPS, SQL Server LocalDB and a 20-connection pool. Client, application and instrumentation shared one process; SQL Server ran separately. Each run owned and removed a fresh database using the existing 14 migrations.

The fixture used 110 fictional accounts, including 100 with all 25 completions. Execution and Hint mocks each delayed 80 ms. Battle generation was mocked with real fallback selection. Configuration was isolated and outbound attempts were denied; recorded external attempts were zero.

Read phases used 1, 5 and 10 actors, ten GET routes and three cycles per actor, with 40 ms pacing. One warm-up per route was excluded. Samples per endpoint were only 3, 15 and 30. This is a short paced burst, not a sustained soak or realistic human session model.

| Actors / reads | Baseline p50 / p95 (ms) | Final p50 / p95 (ms) | Baseline / final throughput (requests/s) | Old-build control p95 (ms) | Unexpected errors |
|---|---:|---:|---:|---:|---:|
| 1 / 30 | 14.0 / 111.2 | 18.7 / 228.3 | 14.6 / 12.2 | 251.1 | 0 |
| 5 / 150 | 13.8 / 149.2 | 16.8 / 351.6 | 64.3 / 48.6 | 684.8 | 0 |
| 10 / 300 | 15.6 / 165.5 | 20.3 / 439.7 | 120.1 / 86.9 | 338.2 | 0 |

The final and additional old-build control each completed 480/480 reads and 794 harness checks. Expected 401/403/429/503 fault outcomes elsewhere are not unexpected errors.

**Interpretation:** final latency was slower than the first baseline, but the contemporaneous old-build control also slowed, with mixed relative ordering. One run per version, short phases, JIT/GC, SQL plans and OS scheduling do not support causal attribution. No performance improvement is claimed, and small regressions are not excluded.

### SQL and resources

Query counts were unchanged across all 30 route/concurrency comparisons. At ten actors, counts including authentication were: account 2, achievements 2, Admin dashboard 10, Admin students 5, certificates 4, challenge GET 4, leaderboard 2, lesson progress 4, stages 2 and student progress 3.

The dashboard was the relative hotspot: final endpoint p95 approximately 601 ms, compared with 763 ms in the contemporaneous old-build control. Its service performs nine fixed queries; the tenth measured command is authentication. This does not establish an N+1 defect or justify a cache/rewrite for the single-Admin demonstration.

| Run | Peak private memory (MiB) | Peak working set (MiB) | Peak managed heap (MiB) |
|---|---:|---:|---:|
| Baseline | 142.5 | 236.6 | 105.2 |
| Final | 163.1 | 259.3 | 127.1 |
| Old-build control | 151.3 | 238.6 | 118.5 |

CPU time for final read phases was 2.38 / 3.47 / 4.75 seconds at 1 / 5 / 10 actors. These counters include the load generator and instrumentation, exclude SQL Server CPU and are not IIS-worker measurements. Working set, private memory and heap must not be added. The 259.3 MiB peak does not demonstrate safe headroom under a nominal 256 MB host limit, nor prove a leak. No long soak or production capacity measurement was performed.

## Concurrency, providers and content

- Eight concurrent Evaluate requests produced eight mock executions but one completion and seven AlreadyCompleted responses. Completion/XP integrity held; duplicate quota consumption is an accepted limitation.
- SQL refresh/logout scenarios covered rotation, stale ancestors, concurrent logout/refresh and unrelated-session isolation. SQLite-only results were not used as SQL Server concurrency proof.
- Hint checks covered three successful hints, fourth-request rejection, saved request-ID replay and failed-reservation recovery.
- The Battle scenario exercised connection lifecycle/gameplay with mocks; eight SubmitAnswer calls had approximately 29 ms p50 / 62 ms p95. This is not browser rendering or internet event latency.
- All 13 fallbacks have recorded live execution evidence. The later readability revision was checked locally: 23 trusted C++ programs compiled with GCC 15.2.0/C++17, exited successfully and matched independently calculated stdout byte-for-byte. Coverage represented all 18 families, 13 fallbacks and selected branch/counter variants, not every possible parameter combination.
- OnlineCompiler.io passed a bounded local compatibility run: 10 submissions, 11 polls and one metadata request. This was functional compatibility evidence, not a throughput or availability benchmark. Historical Gemini generation and Judge0 verification are distinct from current provider health.

### Diversity sample

The offline sample covered 60 five-round batches, 300 exposures, six failure probes and 200 production-randomizer shuffle trials: 1,072 checks passed. Twenty fallback batches exposed 13 distinct programs; fixed-parameter mocks exposed 18, and varied-parameter mocks exposed 97. Mock variation is not evidence of live Gemini creativity.

No normalized duplicate choices or incorrect shuffled mapping occurred. Correct positions over 200 trials were 54 / 36 / 61 / 49. This does not guarantee balanced positions per match. Fallback pools contain 3 / 3 / 3 / 2 / 2 questions by difficulty; 39 of 95 corresponding rounds repeated between adjacent fallback matches. No persistent history prevents cross-match repetition. Plausible distractors and 40-second human suitability remain content-review matters.

## Accepted limitations and deferred findings

The review corrected grading, auth bounds/413 handling and execution-client logging. Other findings were retained as bounded-project trade-offs: shared external quotas and duplicate work; refresh-history retention; repeated small-catalog queries; dashboard/ranking scale; email partial-success recovery; some error classifications; redirect hardening; browser cookie ordering; single-process Battle; frontend trust boundaries; deactivated leaderboard visibility; and best-effort achievement reconciliation.

Documentation now explains manual provider switching and current behavior. It does not silently implement the deferred changes. The architecture remains appropriate to a restricted graduation demonstration; no supported production-user count is asserted.

## Manual execution-provider switch

The same `Judge0Client` serves Challenge and Battle execution. Switching affects both; Gemini configuration is separate. There is no automatic failover.

1. Record the current settings privately and select a reviewed compatible endpoint. Verify its current quota, C++ language ID, authentication header and supported execution limits.
2. Update the existing secret/configuration source for `CodingChallenges:Judge0:BaseUrl`, `ApiKeyHeaderName`, `ApiKey` and `LanguageId`. Review `MemoryLimitKb`, CPU/deadline/polling settings against that provider; do not assume identical semantics.
3. Restart through the normal approved hosting procedure and perform a separately authorized, bounded smoke test with a dedicated account. Check Run status/stdout and incomplete-account Evaluate behavior; an AlreadyCompleted response does not regrade code.
4. Keep frontend contracts unchanged and inspect mapped provider failures. Revert privately recorded settings if compatibility fails. Do not log keys, submission tokens or student code.

Environment variables replace `:` with `__`. No provider address, secret value or hosting account configuration is supplied here. OnlineCompiler.io is the owner-confirmed deployed choice; repository defaults remain Judge0 CE. Neither free-tier availability nor current service health is guaranteed by this record.

## Reproduction entry points

From the solution directory, see [setup](ARCHITECTURE.md#local-setup), the [check runner](../tests/CodyPlus.Authentication.Checks/Program.cs), [stdout checks](../tests/CodyPlus.Authentication.Checks/CodingChallengeOutputBoundsChecks.cs), [input checks](../tests/CodyPlus.Authentication.Checks/AuthenticationInputBoundsChecks.cs), [logging checks](../tests/CodyPlus.Authentication.Checks/ExecutionProviderLoggingChecks.cs) and [SQL hint guide](AI-Integration/Three-Hint-SQL-Integration-Checks.md). Explicitly select offline suites; do not run SQL/live selectors without their prerequisites and authorization. Private benchmark harnesses and logs are not distributed here, so the exact published performance experiment is not turnkey reproducible from the repository alone.
