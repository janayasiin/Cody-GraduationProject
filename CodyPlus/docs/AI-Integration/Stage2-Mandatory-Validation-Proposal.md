# Stage 2 mandatory validation

> Historical filename retained. The original Stage 2 design is implemented; this page also records current Stage 2–5 settings. Older deployment rehearsal notes below are historical procedures, not pending implementation or permission to change a deployed environment.

Mandatory structural validation is implemented. Its option-class flags default to false; effective configuration is environment-specific. The final backend was deployed and manually verified according to the owner. Do not infer production settings solely from repository defaults.

## Current Stage 2-5 configuration

All keys below are under `CodingChallenges:AdvisoryValidation`. Each mandatory flag is independent. The source checks both the catalog stage and mapped activity ID.

| Stage | Mandatory flag | Activity mapping / option-class default | Required concept |
|---|---|---|---|
| 2 | `MandatoryEnabled` | `Stage2ActivityId` / 9 | Compute and print area from length 6 and width 4 |
| 3 | `Stage3MandatoryEnabled` | `Stage3ActivityId` / 14 | Meaningful points 70 / threshold 50 if/else |
| 4 | `Stage4MandatoryEnabled` | `Stage4ActivityId` / 19 | Meaningful for loop printing Gold five times on separate lines |
| 5 | `Stage5MandatoryEnabled` | `Stage5ActivityId` / 24 | Integer array 5, 10, 15, 20, 25; print index 2 |

IDs are defaults for the reviewed catalog, not universal identifiers. Verify the target catalog in another environment. `MandatoryEnabled=true` alone does **not** enable Stages 3–5. Environment keys use double underscores, for example `CodingChallenges__AdvisoryValidation__Stage3MandatoryEnabled`. Stage 1 remains output-based.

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
- `CodingChallenges__AdvisoryValidation__Stage2ActivityId` defaults to 9 in the option class. Verify the target catalog's Stage 2 Coding Challenge, activity order 4, worth 25 XP; the ID is not universally portable.
- `CodingChallenges__AdvisoryValidation__Enabled` still enables advisory-only observation when mandatory mode is off. Both modes share the same mapping and a single analysis per eligible evaluation.

With a mandatory flag on and an incorrect mapping, an otherwise eligible evaluation for that stage returns HTTP 409 `{"status":"NotConfigured"}` before calling the execution provider. Stages 3–5 follow their own flags and mappings above; Stage 2 settings do not alter them.

## Scope of the structural check

The tested subset covers ordinary decimal declarations, multiplication in either order, scoped copies, and temporary products. Canceling arithmetic is an unnecessary rewrite for this task. Hexadecimal notation is valid C++, but the Stage 2 content uses decimal values and the available curriculum files do not establish hexadecimal instruction. A constant conditional uses control flow, which appears after the variables stage. Keep these forms Inconclusive. Broader arithmetic equivalence, literal typing, and control-flow analysis would need their own design and tests.

## Historical Stage 2 deployment rehearsal

1. Confirm the frontend handles the approved HTTP 422 response in an end-to-end rehearsal. Verify SQL Server concurrency with mandatory mode enabled if required for the release.
2. Rehearse importing `content/stage2-coding-challenge.json` against an isolated database. For the intended deployment, verify the catalog activity ID, existing challenge content, and completion state through separately authorized checks. Import the approved content and enable validated mandatory mode before opening Stage 2 for end-to-end testing.
3. Verify hosted Judge0 settings and test a representative workload on IIS x86 InProcess under the 256 MB limit. The local x64 benchmark cannot verify this limit.
4. For rollback, close Stage 2 testing before turning mandatory mode off so the activity cannot award output-only completions during rollback. Preserve existing student progress and content.
