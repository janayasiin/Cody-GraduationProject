# Puzzle Activity integration

The frontend owns questions, answers, drag-and-drop, local validation and navigation.
After all questions in an activity are solved locally, call:

```http
POST /api/student-progress/activities/{activityId}/complete-puzzle
Authorization: Bearer <access-token>
```

No request body is needed. Resolve the actual Puzzle Activity ID from stage details or
GET /api/student-progress/me; never assume IDs equal stage/activity order.
Do not send userId, XP, timestamps, question IDs, answers or success flags. The server
uses the validated JWT subject and route ID only. The endpoint works for all five stages.

Responses contain only a machine-readable status, for example:

```json
{"status":"Completed"}
```

| HTTP | Status |
| --- | --- |
| 200 | Completed |
| 200 | AlreadyCompleted |
| 400 | NotPuzzle |
| 404 | ActivityNotFound |
| 409 | Locked |
| 401 | Missing/invalid authentication or subject (no completion status required) |

Responses from the action have Cache-Control: no-store. Retry safely after network
failures: repeating completion does not create another record or award extra XP.
After either successful status, reload GET /api/student-progress/me for updated XP,
completion counts and unlocking. The existing catalog awards 15 XP per Puzzle, derived
from Activity.XpReward, never a client value or a separate XP balance.
All earlier activities must be completed before a new Puzzle completion. The unique
(UserId, ActivityId) index and existing duplicate-safe repository protect concurrent requests.

## Trust boundary

Completion is a frontend-reported achievement. The server enforces identity, activity
type, prerequisites and one-time recording, but cannot prove the student solved questions.
A student with a valid token can call completion directly once prerequisites are met.
This is the team's approved responsibility split, not server-side answer verification.
Existing JWT and cookie/CSRF flows are unchanged; this endpoint authenticates with Bearer JWT.

## Legacy compatibility

The previous GET /api/activities/{activityId}/puzzle and
POST /api/activities/{activityId}/puzzle/questions/{questionId}/submit routes are disabled
and return 404. Clients using them must switch to frontend-owned content and the endpoint above.
Legacy tables, migrations, imported data, services and CLI importer remain intact for now.
No import or question content is required for the new completion flow, and no migration is needed.
Do not run legacy imports as part of the new integration. Existing activity completions remain valid;
partial legacy question solutions are not prerequisites for frontend-reported completion.

The earlier prepared release packages predate this change and must not be used to deploy this API.
No deployment or production database operation is part of this change.
