# Architecture and local development

[Project overview](../../README.md) · [Security](SECURITY.md) · [Engineering evidence](ENGINEERING_EVIDENCE.md) · [Coding Battle](CODING_BATTLE.md)

## Scope and structure

CodyPlus is a three-layer ASP.NET Core monolith, not a microservice system or an implementation of Clean Architecture. This structure keeps deployment and debugging practical for a university project.

| Component | Responsibilities |
|---|---|
| `CodyPlus.PL` | Controllers, HTTP response mapping, middleware, authentication configuration, SignalR and dependency registration |
| `CodyPlus.BLL` | Application services, learning rules, provider clients, question preparation and Battle coordination |
| `CodyPlus.DAL` | EF Core context, entities, repositories, DTOs, migrations and catalog seeding |
| `tests/CodyPlus.Authentication.Checks` | Executable regression/integration checks with explicit selectors |

Project references are PL → BLL → DAL. DTOs currently reside in DAL. Some services query the DbContext directly; the repository does not claim complete persistence abstraction. Scoped services own database operations; singleton Battle components create scopes for account checks and preparation rather than retaining a DbContext.

```mermaid
flowchart TB
    UI[Frontend] -->|REST| PL[Controllers and middleware]
    UI -->|Header-authenticated Long Polling| HUB[SignalR Hub]
    PL --> BLL[Application services]
    HUB --> CORE[Battle coordinator]
    CORE -->|Account and eligibility checks| BLL
    CORE --> PREP[Question preparation]
    BLL --> DAL[EF Core and repositories]
    DAL --> DB[(SQL Server)]
    BLL -->|Hints| AI[Gemini API]
    BLL -->|Student code| EXEC[Judge0-compatible execution API]
    PREP --> AI
    PREP --> EXEC
```

## Persistent learning model

`ApplicationDbContext` integrates ASP.NET Core Identity with the learning model. Accounts, refresh-token hashes, password-recovery records, stages, activities, completion records, challenge test cases, hint history, achievements and lesson coverage are persisted. The reviewed release contains 14 migrations. Battle adds no database entity or migration.

- Five stages contain five required activities each. Stage IDs, activity IDs and their ordering are different concepts.
- A unique user/activity completion record prevents duplicate completion. XP is derived from completed activities and configured rewards, not accepted from the client.
- Student Progress calculates unlocking and completion from persisted data. The achievement decorator reuses that workflow; achievement reconciliation is best effort after completion.
- Certificate eligibility requires the validated five-stage, 25-activity catalog and all required completions. The API returns eligibility and current account name; the frontend creates the PDF.
- Lesson progress merges range unions without counting overlap twice. Optimistic concurrency protects updates; new lesson completion requires 90% configured coverage. Previously completed lessons remain completed.

The frontend validates Puzzle, Game and Quiz answers and reports lesson playback ranges. The backend enforces identity, prerequisites and persistence; these interfaces are intentionally not anti-cheat guarantees. [Puzzle](puzzle-integration.md), [Game](game-integration.md) and [Quiz](quiz-integration.md) describe this boundary.

## Coding Challenge boundary

Run executes code without completion. Evaluate checks stored tests, rejects truncated stdout and applies configured structural validation before invoking the existing completion workflow. External execution never occurs inside a database transaction held for grading. Concurrent first submissions can duplicate provider work, but cannot duplicate persisted completion or XP.

AI Hint reserves a bounded hint slot, calls Gemini and stores successful output. Replaying a successful request ID returns the saved result. [AI integration](AI-Integration/README.md) is the detailed guide.

## Local setup

Commands below start in the `CodyPlus` solution directory unless stated otherwise. Use a developer-owned SQL Server database. Do not reuse a hosted connection or production credentials.

### 1. Tooling

Install the .NET 10 SDK and SQL Server/LocalDB. EF commands require a compatible EF Core 10 `dotnet-ef` tool; installing tooling is separate from running this guide. No local C++ compiler is required for the application: student submissions use the external service.

```powershell
dotnet restore CodyPlus.slnx
dotnet build CodyPlus.slnx -c Release
dotnet dev-certs https --trust
```

### 2. Development configuration

Use the existing PL User Secrets association, for example with **Manage User Secrets** in Visual Studio. Do not commit the secrets file. These are configuration keys, not supplied credential values:

| Keys | Requirement |
|---|---|
| `ConnectionStrings:DefaultConnection` | Explicit local server and database; review the effective target before migrations |
| `Jwt:Key` | Base64 encoding of at least 32 cryptographically random bytes |
| `Jwt:Issuer`, `Jwt:Audience` | Consistent issuance/validation values; nonempty |
| `Jwt:AccessTokenMinutes`, `Jwt:RefreshTokenDays` | Allowed ranges 1–60 minutes and 1–90 days |
| `EmailSettings:SmtpServer`, `Port`, `SenderEmail`, `SenderName`, `AppPassword` | Valid development SMTP settings; options validate on startup |
| `EmailConfirmation:PublicBaseUrl` | Absolute HTTPS URL without credentials, query or fragment; use the local HTTPS API for local confirmation |
| `IdentitySeed:Enabled`, `StageSeed:Enabled` | Keep false until intentionally bootstrapping the local database |
| `CodingBattle:Enabled` | Start with false; no Battle signing key is required while disabled |

For a **new local environment only**, generate the application key without printing it:

```powershell
$bytes = New-Object byte[] 32
$rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
@{ 'Jwt:Key' = [Convert]::ToBase64String($bytes) } |
    ConvertTo-Json -Compress | dotnet user-secrets set --project CodyPlus.PL
[Array]::Clear($bytes, 0, $bytes.Length)
```

Do not regenerate an existing environment's key as a startup step: it invalidates its access tokens. User Secrets are development storage, not a production vault.

Optional provider configuration uses `CodingChallenges:Gemini:*` and `CodingChallenges:Judge0:*`. Both Gemini workflows share the configured Gemini credential. Real requests require a reviewed model/endpoint, credentials and provider quota. Offline checks use mocks instead. Lesson completion additionally needs `LessonVideos:Stages:<stageOrder>:YouTubeVideoId` and `DurationSeconds` for each stage; use the actual 11-character video ID and duration, not guessed values.

### 3. Migrate only the selected local database

Set Development explicitly, confirm that `DefaultConnection` points to the intended local database, and keep seeders disabled while preparing it:

```powershell
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:IdentitySeed__Enabled = 'false'
$env:StageSeed__Enabled = 'false'
dotnet ef database update --project CodyPlus.DAL --startup-project CodyPlus.PL
```

This command modifies the configured database. It is not a production deployment instruction. Startup does not automatically apply migrations.

### 4. Provision the local catalog and roles intentionally

A fresh migrated database is not a fully populated application. On that database only:

1. Supply local `IdentitySeed:Admin:Email`, `Password` and `FullName` in User Secrets. Identity seeding creates roles and provisions/confirms that configured Admin; it is not public student registration.
2. Enable Identity and Stage seeders for one deliberate local bootstrap:

   ```powershell
   dotnet run --project CodyPlus.PL --launch-profile https -- --IdentitySeed:Enabled=true --StageSeed:Enabled=true --CodingBattle:Enabled=false
   ```

3. Stop the process. Future starts should keep both seeders disabled.
4. Import reviewed Coding Challenge content separately. From the solution directory, repeat this **local-only** command for each stage file, 1 through 5:

   ```powershell
   dotnet run --project CodyPlus.PL --launch-profile https -- --import-coding-challenge-content content/stage1-coding-challenge.json
   ```

   The importer validates the target, catalog/content and full migration history, then imports transactionally. It does not apply migrations. Do not add production opt-in or certificate-bypass switches to local instructions. Puzzle/Game/Quiz content and answer checking are frontend responsibilities; the legacy puzzle importer is not required for their completion flow.

### 5. Run and check

```powershell
dotnet run --project CodyPlus.PL --launch-profile https -- --IdentitySeed:Enabled=false --StageSeed:Enabled=false --CodingBattle:Enabled=false
```

The committed HTTPS profile exposes Swagger at `https://localhost:7219/swagger/index.html`. Secure cookies require HTTPS. Source CORS allows `http://localhost:5173` with credentials; another browser origin needs a separate reviewed configuration/code decision.

See [authentication](AUTHENTICATION.md) for login/CSRF and [Battle](CODING_BATTLE.md) before enabling multiplayer. The check project uses command-line selectors, not a conventional `dotnet test` runner. SQL-specific selectors require their documented disposable-database safeguards.

## Deployment decisions

The verified hosted release is framework-dependent .NET 10 on Windows x86/IIS. The release process used a manifest/hash check, direct MSDeploy WhatIf, configuration/Data Protection preservation rules, no destination-file deletion and application-offline handling. The final sync updated three files and the post-sync comparison reported no remaining differences. Basic availability was checked; platform functionality was subsequently manually verified by the project owner.

Deployment does not imply schema migration. Back up and review migrations separately when a future change requires one. Retain compatible application/database backups and Data Protection keys. Redeploying an application binary is not a substitute for restoring data. Private publish credentials, manifests and recovery records are intentionally not reproduced here.

## Source references

- [Application composition](../CodyPlus.PL/Program.cs)
- [Database context](../CodyPlus.DAL/Data/ApplicationDbContext.cs)
- [Progress service](../CodyPlus.BLL/Services/StudentProgress/StudentProgressService.cs)
- [Certificate service](../CodyPlus.BLL/Services/Certificates/CertificateService.cs)
- [Lesson coverage repository](../CodyPlus.DAL/Repository/LessonVideoProgressRepository.cs)
- [Guarded content importer command](../CodyPlus.PL/Commands/CodingChallengeImportCommand.cs)
