# Game Activity integration

The frontend owns the game, gameplay rules and win detection. After the student wins,
record completion using the authenticated student's access token:

```http
POST /api/student-progress/activities/{activityId}/complete-game
Authorization: Bearer <access-token>
```

No request body is required. Use the existing Game Activity ID from stage/catalog data;
do not infer IDs from stage or activity order. The API gets the student ID from the
validated JWT subject and accepts no client-provided user ID, XP, timestamp or win flag.

Successful responses have a machine-readable status:

```json
{"status":"Completed"}
```

```json
{"status":"AlreadyCompleted"}
```

| HTTP | Status |
| --- | --- |
| 200 | Completed or AlreadyCompleted |
| 400 | NotGame |
| 401 | Missing or invalid Bearer token/subject |
| 404 | ActivityNotFound |
| 409 | Locked |

The endpoint is idempotent, so it is safe to retry after a network failure. The backend
checks sequential activity prerequisites and stores one completion record; XP is derived
from the existing `Activity.XpReward` catalog value (20 XP for Game). Completing a Game
unlocks the next Coding Challenge through the normal progress calculation.

After a successful response, refresh the student's displayed XP, completion counts and
unlock state with:

```http
GET /api/student-progress/me
Authorization: Bearer <access-token>
```

Both endpoints return `Cache-Control: no-store`. Game rules and win detection remain
frontend responsibilities; a student with a valid token can report a win once the
activity is unlocked. No Game-specific persistence or schema change is required.
