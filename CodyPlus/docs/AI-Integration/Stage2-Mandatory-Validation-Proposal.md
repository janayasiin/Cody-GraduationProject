# Stage 2 mandatory validation

The frontend approved the 422 contract. Mandatory validation is implemented locally and defaults to off.

## Evaluation contract

Use the existing authenticated `POST /api/coding-challenges/activities/{activityId}/evaluate` with its existing `sourceCode` request body. For the server-owned Stage 2 Coding Challenge, mandatory mode runs the structural check once after all Judge0 cases pass and before the existing completion service.

| Structural result after Judge0 passes | Response | Completion |
|---|---|---|
| Accepted | Existing HTTP 200 with `{"status":"Completed","completionStatus":"Completed"}` on first completion | Existing one-time completion and 25 XP |
| Rejected | Existing HTTP 200 with `{"status":"Rejected","completionStatus":"Rejected"}` | No completion or XP |
| Inconclusive or analyzer error | New HTTP 422 with `{"status":"StructuralInconclusive","completionStatus":null}` | No completion or XP |

HTTP 422 means the submission passed execution and output checks, and the structural requirement could not be verified. Preserve the code, explain the distinction, and let the student edit and resubmit. If a supported-looking solution still cannot be verified, direct the student to the instructor through the agreed support channel. Handle the machine-readable status even when the HTTP client treats 422 as an error. Use feedback for `Rejected` that covers both output and structural requirements.

Judge0 failures and request cancellation retain their current behavior. Existing completions retain `AlreadyCompleted` and their XP. Verify that the intended Stage 2 activity has no previous output-only completions before opening it for concept-enforcement testing.

## Server settings

- `CodingChallenges__AdvisoryValidation__MandatoryEnabled` defaults to `false`.
- `CodingChallenges__AdvisoryValidation__Stage2ActivityId` is unset by default. Resolve the ID in the target catalog from Stage 2, activity order 4, type Coding Challenge, worth 25 XP. There is no portable activity ID.
- `CodingChallenges__AdvisoryValidation__Enabled` still enables advisory-only observation when mandatory mode is off. Both modes share the same mapping and a single analysis per eligible evaluation.

With mandatory mode on and a missing or incorrect mapping, an otherwise eligible Stage 2 evaluation returns HTTP 409 `{"status":"NotConfigured"}` before calling Judge0. Other stages keep their existing behavior.

## Scope of the structural check

The tested subset covers ordinary decimal declarations, multiplication in either order, scoped copies, and temporary products. Canceling arithmetic is an unnecessary rewrite for this task. Hexadecimal notation is valid C++, but the Stage 2 content uses decimal values and the available curriculum files do not establish hexadecimal instruction. A constant conditional uses control flow, which appears after the variables stage. Keep these forms Inconclusive. Broader arithmetic equivalence, literal typing, and control-flow analysis would need their own design and tests.

## Before deployment

1. Confirm the frontend handles the approved HTTP 422 response in an end-to-end rehearsal. Verify SQL Server concurrency with mandatory mode enabled if required for the release.
2. Rehearse importing `content/stage2-coding-challenge.json` against an isolated database. For the intended deployment, verify the catalog activity ID, existing challenge content, and completion state through separately authorized checks. Import the approved content and enable validated mandatory mode before opening Stage 2 for end-to-end testing.
3. Verify hosted Judge0 settings and test a representative workload on IIS x86 InProcess under the 256 MB limit. The local x64 benchmark cannot verify this limit.
4. For rollback, close Stage 2 testing before turning mandatory mode off so the activity cannot award output-only completions during rollback. Preserve existing student progress and content.
