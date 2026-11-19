# Stage Quiz completion frontend integration

This is the regular Quiz activity in each stage, not a final comprehensive challenge.
The frontend owns questions, scoring and answer validation. The backend records a
frontend-reported completion; it does not verify the Quiz score or answers.

## Endpoint

POST /api/student-progress/activities/{activityId}/complete-quiz
Authorization: Bearer <access-token>

No request body is required. There is no request JSON DTO. Send no userId, score,
answers, XP, timestamp or success flag. The route is the existing Quiz activity ID;
resolve it from stage details or GET /api/student-progress/me, not stage order.
The authenticated user is selected from exactly one nonblank validated JWT sub.
Authorization matches Lesson/Puzzle/Game: valid authentication, no separate role gate.

HTTP 200 responses:
```json
{"status":"Completed"}
```
```json
{"status":"AlreadyCompleted"}
```

| HTTP | Response |
|---|---|
| 400 | {"status":"NotQuiz"} |
| 401 | Missing/invalid JWT or missing/blank/duplicate subject; no custom body guaranteed |
| 404 | {"status":"ActivityNotFound"} |
| 409 | {"status":"Locked"} |

Actions set Cache-Control: no-store. Framework validation/unexpected errors are
separate from these status DTOs. No score or XP total is included in completion responses.

All earlier activities across ordered stages must be complete before a new Quiz
completion. Repeated completion remains AlreadyCompleted. The existing unique
(UserId,ActivityId) index and SQL duplicate-safe repository prevent duplicate XP,
including concurrent inserts. The endpoint works for all five stages without seeding
new activities or creating new tables. XP uses Activity.XpReward (normal Quiz: 30).

## Frontend flow

1. Let the frontend evaluate Quiz answers and decide the approved completion condition.
2. POST this endpoint with no body after that condition is met.
3. On Completed or AlreadyCompleted, refresh GET /api/student-progress/me.
4. Use returned totalXp, completion counts, stage percentages and unlock flags as authoritative.
5. Refresh GET /api/achievements/me when the UI displays badges.

For normal Stage 1, 70 XP becomes 100 XP, its stage progress becomes 100%, and the
next stage Lesson unlocks. Final-stage Quiz completion completes the catalog; there
is no automatic final-challenge/certificate implementation added by this feature.
Locked means show prerequisites and refresh progress; do not bypass with another
completion endpoint. Network retries do not create a second completion or bonus XP.

Existing Puzzle/Game answer checking and Coding Challenge Judge0 evaluation remain
unchanged. This endpoint adds no backend Quiz grading and requires no migration.

## Focused offline verification

From the project root:

    dotnet run --project tests/CodyPlus.Authentication.Checks -c Release --no-build --no-restore -- --offline-quiz-service-checks
    dotnet run --project tests/CodyPlus.Authentication.Checks -c Release --no-build --no-restore -- --offline-quiz-checks

The first runs disposable in-memory SQLite/service checks, existing progress and
achievement regressions. The second also runs the existing JWT-protected loopback
HTTP controller checks (all Lesson/Puzzle/Game and new Quiz outcomes). Neither
selector enters Authentication HTTPS, SQL Server, or live provider modes.
