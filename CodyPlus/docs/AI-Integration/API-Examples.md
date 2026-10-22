# Frontend API examples

Every endpoint requires `Authorization: Bearer <access-token>`. The authenticated user comes from the token's `sub` claim. Send credentials only to the CodyPlus API over HTTPS in production. No endpoint accepts a user ID or XP amount.

Resolve the existing Coding Challenge Activity ID from the Stage/activity catalog. Do not assume database IDs equal Stage or activity order.

## Retrieve

```http
GET /api/coding-challenges/activities/42
Authorization: Bearer <access-token>
```

```json
{
  "activityId": 42,
  "topic": "<content-team topic>",
  "problemStatement": "<content-team statement>",
  "starterCode": "<optional starter code>",
  "publicExamples": [
    { "order": 1, "input": "<public sample input>" }
  ]
}
```

Only unlocked activities can be retrieved. `publicExamples` contains public inputs only; hidden cases and all expected outputs are never included. The evaluator still checks every public and hidden test on the server.

## Run with custom input

```http
POST /api/coding-challenges/activities/42/run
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
POST /api/coding-challenges/activities/42/evaluate
Authorization: Bearer <access-token>
Content-Type: application/json

{"sourceCode":"<student source code>"}
```

All passing test cases:

```json
{"status":"Completed","completionStatus":"Completed"}
```

Repeated passing evaluation:

```json
{"status":"AlreadyCompleted","completionStatus":"AlreadyCompleted"}
```

Failed evaluation:

```json
{"status":"Rejected","completionStatus":"Rejected"}
```

The response does not reveal which test failed or provide test inputs/expected output. A successful evaluation writes one existing progress record, which derives the activity's 25 XP once.

## Hint

```http
POST /api/coding-challenges/activities/42/hint
Authorization: Bearer <access-token>
Content-Type: application/json

{"sourceCode":"<current, possibly incomplete code>"}
```

```json
{"hint":"راجع شرط الحلقة خطوة بخطوة."}
```

## HTTP outcomes

| Status | Meaning |
| --- | --- |
| 200 | Challenge/result returned; evaluation status is `Completed`, `AlreadyCompleted`, or `Rejected` |
| 400 | Invalid source/input or activity is not a Coding Challenge |
| 401 | Missing/invalid JWT or invalid subject claim |
| 404 | Activity does not exist in the current catalog |
| 409 | Activity is locked or challenge content is not configured |
| 429 | Per-IP endpoint rate limit exceeded |
| 503 | Judge0/Gemini provider unavailable or timed out |

All action routes return `Cache-Control: no-store`. After `Completed` or `AlreadyCompleted`, reload `GET /api/student-progress/me` to update XP, completion count, and unlock state. The next activity unlock follows the existing sequential progress rules.
