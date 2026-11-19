# Stage 2 advisory validation

In advisory mode, Judge0 remains the grader. When configured for the Stage 2 Coding Challenge, the backend observes a structural verdict after all Judge0 cases pass and before the existing completion call. Accepted, Rejected, Inconclusive and analyzer errors all take the same completion path. Advisory results stay internal. See [mandatory validation](Stage2-Mandatory-Validation-Proposal.md) for the separate default-off policy.

## Configuration

| Setting | Default | Purpose |
|---|---|---|
| `CodingChallenges:AdvisoryValidation:Enabled` | `false` | Server-side opt-in. A missing section also leaves the feature off. |
| `CodingChallenges:AdvisoryValidation:Stage2ActivityId` | Unset | Positive database activity ID of the Stage 2 Coding Challenge. |

Environment overrides use `CodingChallenges__AdvisoryValidation__Enabled` and `CodingChallenges__AdvisoryValidation__Stage2ActivityId`. Before any pilot, resolve the activity ID in that environment from the catalog by stage order 2 and activity type Coding Challenge. The service checks both the configured ID and the student's server-provided catalog stage order. A missing ID, unknown ID, or mapping to Stage 1 cannot trigger analysis. No migration or content import is required for this feature.

## Diagnostics and rollback

The service emits a Debug event with only the verdict and a fixed category. An analyzer exception is recorded as Inconclusive with category AnalyzerError and without exception details or submitted source. Diagnostic sink failures preserve grading. Request cancellation propagates.

To roll back, remove the enable override or set it to `false`, then restart the process so it reads the disabled setting. No data rollback is needed.

## Verification before enablement

Use the existing `--offline-coding-challenge-checks` selector. It exercises the service with synthetic SQLite data, mocked providers and local HTTP. Concurrent evaluation tests serialize the fixture's final repository write. They do not establish SQL Server duplicate-key behavior or IIS x86 capacity.

The managed analyzer bounds source length and nesting and checks cancellation during lexing and parsing. Measure CPU, memory and request latency under representative IIS x86 concurrency before enabling an advisory pilot. Keep the feature disabled until that measurement and a SQL Server concurrency check are complete.
