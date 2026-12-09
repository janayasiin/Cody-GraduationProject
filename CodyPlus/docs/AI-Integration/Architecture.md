# Architecture

```mermaid
flowchart LR
    FE[React + Monaco] -->|Bearer JWT| API[CodyPlus.PL Controller]
    API --> S[CodingChallengeService in BLL]
    S -->|read challenge and test cases| R[ICodingChallengeRepository]
    R --> G[GenericRepository + EF Core]
    G --> DB[(SQL Server)]
    S -->|run / evaluate source| J[Judge0-compatible HTTPS API]
    S -->|topic + statement + source only| M[Gemini HTTPS API]
    S -->|all cases passed| P[StudentProgressService]
    P --> U[(UserActivityProgresses)]
```

`CodingChallenge` is a one-to-one content record for an existing `Activity` whose type is `CodingChallenge`. Its ordered test cases belong to that content record. The five-stage Activity catalog remains unchanged. The GET contract may expose public sample inputs only; it never exposes hidden test cases or any expected output.

The migration adds only `CodingChallenges` and `CodingChallengeTestCases`. The Activity foreign key is restricted so content is not silently removed with an activity; test cases cascade with their challenge. Unique indexes enforce one challenge per activity and one row per case order.

```mermaid
sequenceDiagram
    participant UI as React
    participant API as CodyPlus API
    participant BLL as CodingChallengeService
    participant DB as SQL Server
    participant J0 as Judge0
    participant Gemini as Gemini API
    participant SP as StudentProgressService
    UI->>API: POST /run (sourceCode, stdin)
    API->>BLL: JWT subject + request
    BLL->>DB: Validate unlocked activity and configured content
    BLL->>J0: Execute with fixed C++ language/resource limits
    J0-->>BLL: bounded output/status
    BLL-->>UI: run result (no progress write)
    UI->>API: POST /evaluate (sourceCode)
    API->>BLL: JWT subject + source only
    BLL->>DB: Load ordered server test cases
    loop Each case
        BLL->>J0: Execute source with server-owned stdin
        J0-->>BLL: status and stdout
    end
    alt Every test and required structural check passes
        BLL->>SP: CompleteCodingChallengeAsync(user, activity)
        SP->>DB: Insert unique UserActivityProgress row
        BLL-->>UI: Completed or AlreadyCompleted
    else Any test fails
        BLL-->>UI: Rejected without test details
    end
    UI->>API: POST /hint (requestId, sourceCode)
    API->>BLL: JWT subject + source
    BLL->>DB: Load public challenge statement fields
    BLL->>Gemini: topic + statement + source only
    Gemini-->>BLL: brief hint
    BLL-->>UI: hint (or safe 503)
```

The actual implementation calls Gemini from the BLL hint operation; the diagram's final response arrow is illustrative. `Run` never invokes completion. `Evaluate` never accepts a client success flag, user ID, XP value, test result, or completion timestamp. It rejects truncated stdout before output acceptance and applies mandatory structural checks when enabled. Rejection and inconclusive analysis do not award XP. Existing unique progress storage makes repeated and concurrent completion persistence idempotent; it does not deduplicate external execution work.

Provider selection is manual. This page covers Coding Challenge workflows only; see the [platform architecture](../ARCHITECTURE.md) and [Battle preparation design](../CODING_BATTLE.md). Public source-controlled educational content is not a hidden server secret; the API still withholds test answers and hidden-case details.

## Content import

`CodingChallengeContentImporter` is called only by the command-line import path. Normal startup does not import content. It maps `stageOrder` to the existing Stage row and locates its order-4 Coding Challenge Activity; no Activity ID assumption is made. The repository imports transactionally, serializes SQL Server imports with an application lock, permits exact repeated imports, rejects modifications to existing content, and refuses first-time content additions after an activity completion exists.

The importer expects JSON records with `stageOrder`, `topic`, `problemStatement`, optional `starterCode`, and ordered `testCases` containing `order`, `input`, `expectedOutput`, and `isHidden`. Reviewed educational fixtures may be stored under `content/`; API responses still withhold hidden-case details and expected outputs. Never add credentials or private student data to fixtures, documentation or appsettings.

Example structure only (not an actual CodyPlus challenge):

```json
[
  {
    "stageOrder": 1,
    "topic": "<content-team topic>",
    "problemStatement": "<content-team statement>",
    "starterCode": "<optional C++ starter>",
    "testCases": [
      { "order": 1, "input": "<input>", "expectedOutput": "<expected output>", "isHidden": false },
      { "order": 2, "input": "<hidden input>", "expectedOutput": "<hidden expected output>", "isHidden": true }
    ]
  }
]
```

Run an import only after deploying the migration and reviewing the exact content file. In Development, the command requires a LocalDB `DefaultConnection`:

```powershell
dotnet run --project CodyPlus.PL -- --import-coding-challenge-content content\coding-challenges.json
```

In Production, set `ASPNETCORE_ENVIRONMENT=Production`, supply `DefaultConnection` through deployment secrets, and provide the production opt-in plus exact server/database confirmations. Do not place the connection string in the command:

```powershell
dotnet run --project CodyPlus.PL -- --import-coding-challenge-content content\coding-challenges.json `
  --allow-production-coding-challenge-import true `
  --confirm-coding-challenge-server "<exact configured SQL Server>" `
  --confirm-coding-challenge-database "<exact configured database>"
```

The CLI verifies that applied migrations exactly match the application's migration set and does not apply migrations. Encrypted SQL is mandatory. If the host requires `TrustServerCertificate=True`, add `--allow-unverified-coding-sql-certificate true`; this explicitly accepts encrypted traffic without validating the server certificate identity. Back up the database and verify the migration separately before importing. Normal API startup never imports content.
