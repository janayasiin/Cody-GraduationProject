# Coding Battle

[Project overview](../../README.md) · [Architecture](ARCHITECTURE.md) · [Security](SECURITY.md) · [Evidence](ENGINEERING_EVIDENCE.md)

## Current scope

Coding Battle is a deployed, owner-verified two-student C++ output-prediction feature. The earlier production pilot confirmed matchmaking, questions, timers, scoring, chat, results and Play Again; the final backend release was subsequently deployed and manually verified. This is not a claim that every outage/browser/capacity scenario was tested in production.

Repository default: `CodingBattle:Enabled=false`. Enabling requires a separately configured key and reviewed hosting limits. The reported pilot uses one room and two initialized, pending and queued students. Those are deployment choices, not the larger repository capacity defaults or a measured capacity guarantee.

User-role students can initialize a lobby. Matchmaking requires backend certificate eligibility: all 25 required activities across the validated five-stage catalog. An ineligible student receives a locked lobby; the PDF is irrelevant. Admin-only accounts cannot play. Match scores never write learning XP, progress, certificates, achievements or leaderboard records.

## Authentication lifecycle

1. Use normal application authentication. Obtain/refresh the application access JWT through the existing cookie/CSRF contract.
2. Call `POST /api/coding-battle/token` with the application Bearer JWT and User role. Send no body or student ID; no CSRF header is required for this Bearer-only endpoint.
3. Success is HTTP 200 with `battleToken` and `expiresAt`. Store the credential only for this captured connection attempt; do not log it.
4. Start `/hubs/coding-battle` using that dedicated token, **Long Polling only**, with negotiation enabled. Supply the token through the SignalR client's access-token mechanism, which uses headers for this permitted transport. Never build a token-bearing URL or enable fallback to SSE/WebSockets.
5. Register event handlers before start/invocation, then call `InitializeLobby`. Buffer early events until its `connectionSessionId` is known. Do not enable automatic reconnect.

REST failures include 401/403, 409 ProblemDetails `TOKEN_EXPIRING`, 429 `RATE_LIMITED` and 503 `BATTLE_UNAVAILABLE`. Middleware can also return empty/non-JSON failures. Check HTTP status and content type before parsing. Hub business errors instead arrive in `BattleReply.error.code`; transport promise rejection is a third, distinct failure layer.

The separate signing key uses `CodingBattle:Authentication:SigningKey`: Base64 encoding of at least 32 random bytes, distinct from the application key. The credential ceiling is 400 seconds and never exceeds the parent application's expiration. At default settings, issuance needs at least 290 seconds remaining; admission requires 280. Acquire comfortable headroom rather than targeting exact boundaries. Closing begins when the remaining budget is insufficient to admit another complete game. Do not use a refresh in `accessTokenFactory` to change identity mid-negotiation; capture one immutable Battle token per attempt.

Tokens are atomically negotiation/connection-bound and cannot be replayed for another connection. Normal REST and Battle token domains reject each other's credentials. Every transport request checks ownership and account validity. Fresh-token acquisition and connection teardown must be serialized across Play Again, logout and account changes.

## Methods and events

All method request IDs are nonempty UUIDs. Reuse one only for an identical retry; changing its payload can produce `REQUEST_ID_CONFLICT`. Wire JSON is camelCase. Exact records are in [BattleDtos](../CodyPlus.DAL/DTOs/CodingBattle/BattleDtos.cs).

| Client method | Request fields | Success data |
|---|---|---|
| `InitializeLobby` | `requestId` | `connectionSessionId`, `isEligible`, `studentName`, `settings` |
| `FindOpponent` | `requestId` | `queueEntryId` |
| `CancelSearch` | `requestId`, `queueEntryId` | `queueEntryId` |
| `SubmitAnswer` | `requestId`, `roomId`, `roundId`, `choiceId` | `roomId`, `roundId`, `choiceId`, `acceptedAtUtc`, `isDuplicate` |
| `SendChat` | `requestId`, `roomId`, `text` | `roomId`, `messageId`, `sentAtUtc` |
| `LeaveBattle` | `requestId`, `roomId` | `roomId`, `outcome` |

Each reply has `requestId`, `success`, nullable `data`, nullable `error` and `serverTimeUtc`. An error contains `code`, `message` and nullable `retryAfterMilliseconds`.

All eleven events use `{connectionSessionId, sequence, serverTimeUtc, data}`. Sequence is connection-specific, not a room-global counter. Discard stale account/connection generations and obsolete room/round messages.

| Event | Main transition/data |
|---|---|
| `QueueStateChanged` | Queue ID, Searching/Cancelled/Removed and optional reason |
| `MatchFound` | Room and queue IDs, local player ID, both players, settings and scores |
| `BattlePreparing` | Room ID and preparation deadline |
| `CountdownStarted` | Room ID, countdown length and battle start time |
| `RoundStarted` | Room/round IDs, round number/count, duration, open/deadline timestamps, question and scores |
| `OpponentAnswered` | Opponent answered; no correctness disclosure |
| `RoundClosed` | Correct choice, explanation, both results/scores and next-round/final-result time |
| `MatchFinished` | Victory/Defeat/Draw, reason, optional winner ID and final scores |
| `BattleCancelled` | Room ID and reason |
| `ChatMessageReceived` | Room/message IDs, sender ID/name, text and timestamp |
| `SessionEnding` | Reason, message and close time |

The DTO source is the exhaustive field/nullability reference; public questions contain no answer key or explanation until round closure. The [Hub](../CodyPlus.PL/Hubs/CodingBattleHub.cs) exposes exactly these six methods.

## Gameplay and timing

Lifecycle: lobby → queue → match/preparation → countdown → round → intermission → final result. Pairing, answers, timeout and withdrawal/disconnect outcomes are server-authoritative. A correct answer awards one point, with no speed bonus. Scores are published at round closure, not the answer receipt. Both answers can close a round early; otherwise the unanswered player's TimeOut occurs at the authoritative deadline.

Defaults: five rounds × 40 seconds, five-second countdown, three-second intermissions and three-second final-result display. Render received settings/deadlines instead of hardcoding them. Monotonic server timing and stale-timer checks coordinate transitions. Duplicate receipts and immutable terminal outcomes prevent repeated scoring or competing final outcomes.

Parameterized admission formula: preparation 30 + countdown 5 + rounds 200 + intermissions 12 + final display 3 + safety 30 = 280 seconds. Issuance adds the ten-second initialization allowance = 290. The 400-second credential ceiling does not guarantee unlimited queue waiting or another match; Play Again must deliberately stop the old connection and obtain a fresh credential with enough budget.

## Questions and AI

The 18 trusted families support five difficulty tiers. Shorter configured matches use the first N tiers. Selection is difficulty-first with preferred concept diversity, not fixed curriculum ordering. Parameter predicates reject degenerate questions; difficulty is not accepted from Gemini labels.

Gemini supplies `templateId`, `parameters`, `prompt` and four `choices` only. It does not supply the authoritative answer index or executable source. The backend renders beginner-friendly C++ with four-space formatting and `using namespace std;`, calculates expected output and generates explanations. Judge0-compatible execution must agree with the calculated output and exactly one normalized choice. The backend derives the answer, shuffles once and freezes the same order for both players.

A valid deduplicated fallback sequence is reserved before provider work. The embedded bank contains 13 questions. Partial AI success preserves each original difficulty slot; failures substitute only eligible fallback content. Preparation permits one Gemini batch and at most the configured round count of question-verification submissions, bounded by the 28-second provider cutoff inside the default 30-second preparation window. No question-provider work is needed during active rounds.

Canonical fallback checksum: `BAAF8A306CB1180118656080623D83FA29FD6A3CB3D8F08A8936F7E512888D98`. `liveJudge0Verified=true` records historical bank verification, not continuous availability. The later rendered-source readability revision has separate 23-program local compiled evidence. [Evidence and diversity limits](ENGINEERING_EVIDENCE.md#concurrency-providers-and-content) explains that distinction.

## Frontend and failure handling

- Render C++ in an LTR code block with preserved whitespace, four-space indentation and horizontal scrolling. Syntax highlighting is optional. Never use untrusted HTML for code or chat.
- Preserve multiline choice text, spaces and newlines. Submit a received `choiceId`; do not reorder choices or calculate correctness independently.
- `NOT_ELIGIBLE` means locked learning progress; `CONNECTION_IN_USE` means another initialized connection owns that student. `ARENA_FULL` and `QUEUE_FULL` are capacity outcomes, not authentication failures.
- Handle `TOKEN_EXPIRING`/`SESSION_EXPIRED` by ending the old attempt and deliberately acquiring a fresh credential. Do not blindly retry every 401/409 or loop on unavailable capacity.
- `INVALID_REQUEST`, `REQUEST_ID_CONFLICT`, `RATE_LIMITED`, `SERVER_BUSY`, `ACCOUNT_UNAVAILABLE` and `BATTLE_UNAVAILABLE` require distinct validation, retry or exit handling. Consult server reply codes; HTTP transport errors may have no business reply.
- An uncertain SubmitAnswer delivery is not proof of rejection. Preserve the room/round/request identity, reconcile closure events and avoid inventing a score. Disconnect ends the attempt; there is no state-recovery REST endpoint.
- CancelSearch and LeaveBattle have reserved bounded coordinator control handling under normal quota/cache exhaustion. They still require successful transport authentication. A database outage or saturated auth boundary can prevent handler execution; server-side abort/disconnect cleanup provides bounded fallback behavior, not guaranteed immediate control success.
- On logout/account switch, stop the captured connection, discard its token and ignore late events before another account starts. Do not let delayed asynchronous work restore an old session. Existing REST logout semantics are unchanged.

## Hosting constraints

The host reports a single normal IIS worker; process recycling loses matches and registry bindings. Bounded rooms, queues, authentication work, receipts and outbound delivery protect resources but do not prove sufficient memory under every workload. Slow/non-cooperative database work retains its permit until completion; timeout responses do not free resources prematurely. Real browser cookie behavior, sustained hosting load and formal human timing for both Very Hard families remain narrower than the full automated coverage. No horizontal scale or reconnect guarantee is claimed.

Source references: [coordinator](../CodyPlus.BLL/Services/CodingBattle/BattleCoordinator.cs), [room transitions](../CodyPlus.BLL/Services/CodingBattle/BattleCoordinator.Rooms.cs), [question service](../CodyPlus.BLL/Services/CodingBattle/BattleQuestionService.cs), [validator](../CodyPlus.BLL/Services/CodingBattle/BattleQuestionValidator.cs), [options](../CodyPlus.BLL/Services/CodingBattle/BattleOptions.cs) and [transport security](../CodyPlus.PL/Hubs/BattleTransportSecurity.cs).
