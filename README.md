# CodyPlus

### Learn C++ through practice, progress and real-time competition

CodyPlus is a **final-year university team graduation project** in **Computer Systems Engineering at Palestine Technical University – Kadoorie (PTUK)**. It guides beginners through five C++ learning stages with video lessons, puzzles, games, coding challenges and quizzes, supported by progress tracking, AI-powered hints and a two-player Coding Battle.

**Backend development — [Jana Yassin](https://github.com/janayasiin), Backend Developer | .NET**  
I was responsible for backend development: REST APIs, database integration, authentication, learning workflows, real-time Coding Battle, Google Gemini API integration, external C++ execution, testing and deployment. My teammates handled the remaining project responsibilities. Google Gemini API integration powers coding hints and structured Battle question preparation.

[LinkedIn](https://www.linkedin.com/in/jana-m-yassin/) · [Live backend](https://codyplus.runasp.net) · [Swagger](https://codyplus.runasp.net/swagger/index.html)

![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
![CSharp](https://img.shields.io/badge/C%23-Backend-512BD4)
![SQL Server](https://img.shields.io/badge/SQL_Server-EF_Core-CC2927)
![SignalR](https://img.shields.io/badge/SignalR-Real_Time-0078D4)

## Backend engineering highlights

- **Learning integrity:** persisted completions and prerequisite checks control unlocking and rewards; concurrent submissions cannot award an activity's XP twice.
- **Session coordination:** atomic refresh-token rotation and session-chain logout use SQL Server transaction-owned application locks while preserving unrelated device sessions.
- **Real-time correctness:** server-authoritative matchmaking, deadlines, scoring and terminal outcomes, with bounded queues and cleanup.
- **Separated authentication:** dedicated, connection-bound Battle JWTs and header-only Long Polling isolate multiplayer access from ordinary REST authentication.
- **Safe integration boundaries:** external C++ execution, independently verified Battle answers, idempotent hint requests and sanitized provider diagnostics.
- **Evidence-driven fixes:** regression coverage for truncated-output grading, authentication input limits, HTTP 413 handling and execution-token logging.

## What students and administrators can do

| Feature | Backend responsibility |
|---|---|
| Five-stage learning path | Serve the catalog, enforce prerequisites and record completion |
| Video lessons | Merge reported watched ranges without double counting; require 90% coverage for new completions |
| Puzzles, games and quizzes | Record frontend-validated success with identity, unlocking and reward checks |
| Coding Challenges | Run C++, grade stored test cases and enforce configured programming-concept requirements |
| AI hints | Provide up to three saved hints per challenge, with history and request-ID replay |
| Progress and rewards | Track completions, derive XP, award achievements and provide leaderboard views |
| Certificates | Verify all 25 required completions and return the student's current name |
| Administration | Search/manage students, coordinate account confirmation/deactivation and report dashboard statistics |

The frontend owns presentation, Puzzle/Game/Quiz answer checking, video playback reporting and certificate rendering/PDF download. The backend enforces workflow and persistence. Video tracking is an approved trust boundary, not an anti-cheat system.

## Architecture

A **three-layer monolith** keeps the graduation-project backend straightforward to deploy and test:

- **PL:** controllers, middleware, authentication configuration and SignalR.
- **BLL:** application services, learning rules, provider integrations and Battle coordination.
- **DAL:** EF Core, entities, repositories, DTOs and migrations.

```mermaid
flowchart TB
    UI[Frontend application] -->|Application JWT / REST| API[ASP.NET Core controllers]
    UI -->|Battle JWT / Long Polling| HUB[SignalR Hub]
    API --> SERVICES[Application services]
    HUB --> BATTLE[In-memory Battle coordinator]
    BATTLE -->|Account and eligibility| SERVICES
    BATTLE --> PREP[Question preparation]
    SERVICES --> DAL[EF Core and repositories]
    DAL --> SQL[(SQL Server)]
    SERVICES -->|Hints| AI[Google Gemini API]
    SERVICES -->|Student C++| EXEC[Judge0-compatible execution API]
    PREP --> AI
    PREP --> EXEC
```

[Architecture and local setup](CodyPlus/docs/ARCHITECTURE.md) · [Security design](CodyPlus/docs/SECURITY.md)

## Coding Challenges and AI

**Run** returns execution feedback without completing an activity. **Evaluate** checks server-owned test cases and configured structural requirements before recording completion. In mandatory mode, output matching alone is insufficient for Stages 2–5. Truncated stdout cannot pass grading, while Run retains bounded previews.

Gemini provides coding hints and structured Battle question candidates. For Battle, trusted backend templates—not model-authored source—render the C++ and calculate expected output. External execution must agree, and exactly one choice must match; the backend derives the correct answer.

The execution client uses a Judge0-compatible submission/polling API. **OnlineCompiler.io is the owner-confirmed active deployed provider**; repository defaults remain Judge0 CE. Switching is manual, with provider-specific authentication, language and limit checks. There is no automatic failover, and student code never runs inside the API process.

[AI and execution integration](CodyPlus/docs/AI-Integration/README.md)

## Real-time Coding Battle

Two eligible students are automatically paired for five rounds of C++ output prediction. Default rounds last **40 seconds**, progressing from Very Easy to Very Hard. Difficulty follows trusted template profiles and parameter constraints rather than fixed topic ordering or Gemini labels.

- Synchronized countdowns, chat, round feedback and win/loss/draw results.
- One point per correct answer; no speed bonus.
- **18 semantic template families** and **13 reviewed fallback questions**.
- Identical frozen questions and shuffled choices for both players.
- Server-controlled answers, scoring, deadlines and disconnect outcomes.

Matchmaking requires backend certificate eligibility, not PDF download. Battle points do not affect learning XP, progress, achievements or the leaderboard. State is process-local: recycling loses active matches, and automatic reconnect is intentionally unsupported.

[Battle architecture and integration](CodyPlus/docs/CODING_BATTLE.md)

## APIs at a glance

| Area | Representative route |
|---|---|
| Authentication / account | `/api/auth/*`, `/api/account/me` |
| Learning / progress | `/api/stages`, `/api/student-progress/me` |
| Coding Challenges | `/api/coding-challenges/activities/{activityId}` |
| Certificate eligibility | `/api/certificates/me` |
| Administration | `/api/admin/students`, `/api/admin/dashboard` |
| Battle | `/api/coding-battle/token`, `/hubs/coding-battle` |

Student and Admin clients share authentication infrastructure; Admin management is role-protected server-side. Cookie-based session operations use CSRF protection, while protected resource APIs use Bearer authentication. See [authentication](CodyPlus/docs/AUTHENTICATION.md) and [response codes](CodyPlus/docs/AUTHENTICATION_RESPONSE_CODES.md).

## Verification and engineering evidence

Verification combines isolated SQLite and SQL Server checks, real local HTTP/SignalR integration, mocked provider failures and bounded historical live-provider verification.

- SQL Server regressions cover refresh/logout concurrency and unrelated-session isolation.
- Concurrent Evaluate checks preserved one completion and one XP award.
- **23 trusted C++ programs** compiled locally and matched exact expected stdout, covering all 18 families and 13 fallback programs with selected variants.
- A controlled local workload completed **480/480 reads with no unexpected errors** at 1, 5 and 10 simulated actors, using mocked external services.
- The final release received isolated startup checks, hash-verified deployment and owner-confirmed manual platform verification.

These results are scoped evidence, not production-capacity, complete-security or performance-improvement claims. Detailed assertion counts, latency percentiles, CPU/memory methodology, provider verification and accepted limitations are in [Engineering Evidence](CodyPlus/docs/ENGINEERING_EVIDENCE.md).

## Run locally

Requirements: .NET 10 SDK, a developer-owned SQL Server/LocalDB database and local HTTPS. Confirmation/recovery workflows require development SMTP settings; real AI/execution workflows require separately configured provider credentials.

From the repository root:

```powershell
cd CodyPlus
dotnet restore CodyPlus.slnx
dotnet build CodyPlus.slnx -c Release
dotnet dev-certs https --trust
```

Use **Manage User Secrets** for local connection, JWT and email configuration. Apply migrations only to the verified local target, then intentionally provision roles/catalog and import reviewed challenge content. A fresh clone/database is not prepopulated; startup does not apply migrations automatically.

After completing the [setup guide](CodyPlus/docs/ARCHITECTURE.md#local-setup):

```powershell
dotnet run --project CodyPlus.PL --launch-profile https -- --IdentitySeed:Enabled=false --StageSeed:Enabled=false --CodingBattle:Enabled=false
```

Local Swagger: `https://localhost:7219/swagger/index.html`. Start with Battle disabled; enabling it requires a separate signing key. Never reuse production credentials for local development.

## Deployment and practical trade-offs

The verified deployment targets **framework-dependent .NET 10 on Windows x86/IIS**. Its release procedure used payload hashes, a deployment preview, preserved hosted configuration/Data Protection keys, no destination-file deletion and post-deployment checks.

The project deliberately avoids distributed infrastructure: Battle requires a single process, external services impose quota/availability limits, and concurrent first Evaluates can duplicate provider work without duplicating rewards. Browser session coordination and provider differences remain explicit integration responsibilities. Local load measurements do not establish a hosted user limit.

## Team and attribution

CodyPlus is a Computer Systems Engineering team graduation project at **Palestine Technical University – Kadoorie (PTUK)**. **Jana Yassin** was responsible for backend development; teammates contributed the remaining project responsibilities.

[GitHub](https://github.com/janayasiin) · [LinkedIn](https://www.linkedin.com/in/jana-m-yassin/)
