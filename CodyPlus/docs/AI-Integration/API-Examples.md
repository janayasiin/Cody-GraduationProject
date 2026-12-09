# Frontend API examples

Every endpoint requires `Authorization: Bearer <access-token>`. The authenticated user comes from the token's `sub` claim. Send credentials only to the CodyPlus API over HTTPS in production. No endpoint accepts a user ID or XP amount.

Resolve the Coding Challenge Activity ID from the Stage/activity catalog. Do not assume database IDs equal Stage or activity order. These examples use the reviewed Stage 2 mapping (activity 9); response wording/public inputs below are illustrative, not a production data dump. Expected output for this task is 24.

## Retrieve

```http
GET /api/coding-challenges/activities/9
Authorization: Bearer <access-token>
```

```json
{
  "activityId": 9,
  "topic": "Variables and Arithmetic",
  "problemStatement": "Calculate and print the area of a rectangle with length 6 and width 4.",
  "starterCode": null,
  "publicExamples": [
    { "order": 1, "input": "<public sample input>" }
  ]
}
```

Only unlocked activities can be retrieved. `publicExamples` contains public inputs only; hidden cases and all expected outputs are never included. The evaluator still checks every public and hidden test on the server.

## Run with custom input

```http
POST /api/coding-challenges/activities/9/run
Authorization: Bearer <access-token>
Content-Type: application/json

{"sourceCode":"#include <iostream>\nint main() { int n; std::cin >> n; std::cout << n * 2; }","stdin":"5"}
```

```json
{
  "status": "Accepted",
  "stdout": "10",
  "stderr": null,
  "compileOutput": null,
  "executionTime": "0.01",
  "memoryKb": 1234
}
```

Other code-run statuses include `CompilationError`, `RuntimeError`, and `TimeLimitExceeded`. Running never completes the activity or awards XP.

## Evaluate

```http
POST /api/coding-challenges/activities/9/evaluate
Authorization: Bearer <access-token>
Content-Type: application/json

{"sourceCode":"#include <iostream>\nusing namespace std;\n\nint main() {\n    int length = 6;\n    int width = 4;\n    int area = length * width;\n\n    cout << area;\n    return 0;\n}"}
```

All passing test cases **and any enabled mandatory structural requirement**:

```json
{"status":"Completed","completionStatus":"Completed"}
```

Already-completed activity (short-circuits without another execution; this does not regrade the new source):

```json
{"status":"AlreadyCompleted","completionStatus":"AlreadyCompleted"}
```

Failed evaluation:

```json
{"status":"Rejected","completionStatus":"Rejected"}
```

When mandatory validation is enabled, hardcoding `cout << 24` does not establish the required computation. An inconclusive structural check returns HTTP 422 with the JSON below; it awards no completion or XP. Preserve the code and let the student edit it.

```json
{"status":"StructuralInconclusive","completionStatus":null}
```

The response does not reveal which test failed or provide test inputs/expected output. Truncated execution output is rejected even if the bounded preview appears correct. A successful evaluation writes one existing progress record, which derives the activity's 25 XP once.

## Hint

```http
POST /api/coding-challenges/activities/9/hint
Authorization: Bearer <access-token>
Content-Type: application/json

{"requestId":"3a52d167-6e94-4596-a07e-43b8c25dd6b6","sourceCode":"<current, possibly incomplete code>"}
```

```json
{
  "hint": "راجع حساب المساحة باستخدام الطول والعرض.",
  "hintNumber": 1,
  "hintsUsed": 1,
  "hintsRemaining": 2,
  "requestId": "3a52d167-6e94-4596-a07e-43b8c25dd6b6"
}
```

The backend allows at most three successfully generated hints per student and Coding Challenge Activity. The frontend must generate a UUID for each new hint action and send it as `requestId`. If the same action is retried after a timeout or lost response, reuse the same UUID; the backend replays the saved result without another Gemini request. A genuinely new hint action must use a new UUID. Missing or invalid UUIDs return HTTP 400.

Retrieve the authenticated student's saved hints and quota with:

```http
GET /api/coding-challenges/activities/9/hints
Authorization: Bearer <access-token>
```

```json
{
  "hintsUsed": 1,
  "hintsRemaining": 2,
  "generationInProgress": false,
  "hints": [
    { "hintNumber": 1, "hint": "راجع حساب المساحة باستخدام الطول والعرض.", "generatedAt": "2026-10-27T12:00:00Z" }
  ]
}
```

The history endpoint returns only the caller's generated hints for that activity. It never includes source code, prompts, hidden tests, or expected outputs. Both routes set `Cache-Control: no-store`.

## HTTP outcomes

| Status | Meaning |
| --- | --- |
| 200 | Challenge/result returned; evaluation status is `Completed`, `AlreadyCompleted`, or `Rejected` |
| 400 | Invalid source/input or activity is not a Coding Challenge |
| 401 | Missing/invalid JWT or invalid subject claim |
| 404 | Activity does not exist in the current catalog |
| 409 | Activity is locked, challenge content is not configured, or hint generation is already in progress |
| 422 | Mandatory structural analysis is inconclusive (`StructuralInconclusive`); no completion |
| 429 | Per-IP endpoint rate limit exceeded or the three-hint quota is exhausted (`HintLimitReached`) |
| 503 | Judge0/Gemini provider unavailable or a temporary hint reservation lock timeout (`HintReservationUnavailable`; retry after 5 seconds) |

All action routes return `Cache-Control: no-store`. After `Completed` or `AlreadyCompleted`, reload `GET /api/student-progress/me` to update XP, completion count, and unlock state. The next activity unlock follows the existing sequential progress rules.
