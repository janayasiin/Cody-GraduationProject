# Three-Hint SQL Server Integration Checks

These checks exercise the committed `CodingChallengeHintRepository` and `CodingChallengeService` against a newly created, disposable local SQL Server database. Gemini is replaced with a deterministic in-process fake. The checks never read application connection strings and never call Gemini or Judge0.

## SQL hint checks

Prerequisites:

- An accessible **local SQL Server default instance**, or the specific existing LocalDB instance **`(localdb)\MSSQLLocalDB`**. Other named instances, other LocalDB instances, and remote servers are rejected.
- Windows Integrated Authentication for the current account.
- Permission to create and drop a database on that local instance.
- A SQL Server TLS certificate trusted by the machine. The harness requires encryption and `TrustServerCertificate=False`; it intentionally does not bypass certificate validation.
- Release dependencies already restored.

From the CodyPlus project root in PowerShell, set only the test host name and run the explicit opt-in selector:

```powershell
$env:CODYPLUS_HINT_SQL_CHECKS_SERVER = 'localhost'
dotnet run --project .\tests\CodyPlus.Authentication.Checks\CodyPlus.Authentication.Checks.csproj -c Release -- --coding-challenge-hints-sql-only --allow-create-coding-challenge-hints-test-db true
```

The selector executes before the normal checks and returns before the Authentication HTTPS harness. It runs only the hint-specific SQL tests. Without both the selector, `--allow-create-coding-challenge-hints-test-db true`, and the explicit host environment variable, the runner exits without opening a SQL connection. Targets are explicitly allowlisted local default-instance names plus `(localdb)\MSSQLLocalDB` (case-insensitive). Arbitrary instance names, ports, protocol prefixes, and connection-string syntax are rejected. The harness constructs a fresh connection string using Integrated Security, encryption, and certificate validation; it never reads `appsettings`, User Secrets, or another application's connection string.

For the LocalDB option, set the following instead of `localhost` before the same SQL selector, only after execution is approved:

```powershell
$env:CODYPLUS_HINT_SQL_CHECKS_SERVER = '(localdb)\MSSQLLocalDB'
```

This selects an instance, not the application's `CodyPlusDb`. The runner still creates only a new randomly named test database. LocalDB must be accessible under the Windows identity running the checks; visibility in Visual Studio does not prove accessibility from another process context. The runner does not create or configure a LocalDB instance. Encryption and `TrustServerCertificate=False` remain mandatory for this option too: successful application connections with different trust settings do not establish compatibility. If connectivity or TLS validation fails, stop and investigate separately; do not bypass validation. LocalDB behavior tests do not verify production network/TLS configuration. The same LocalDB option is available for the separate migration-chain selector below.

Every run chooses a cryptographically random database name matching `CodyPlus_HintIntegrationTest_<32 lowercase hex characters>`. It checks that the name does not already exist, creates it, and marks it as owned by this run only after `CREATE DATABASE` succeeds. Hint checks use EF `EnsureCreated` on that empty database; they do not run migrations. Cleanup runs after contexts and SQL lock transactions are disposed and drops only that exact generated name, and only when this process successfully created it. If creation succeeds but the process is forcibly terminated, the temporary database may remain; inspect and remove only the exact test database after confirming no test is running.

The deterministic Gemini fake supplies test hints and can simulate a provider failure. Judge0 is a fail-fast fake that throws if called. The suite covers:

- Three successful hints and rejection of a fourth without another generated row.
- Quota isolation by student and by activity.
- Persisted hint history ordered by hint number.
- Replay of a generated request ID without another Gemini call.
- Concurrent reservations, with one pending owner and one in-progress result.
- Failed-generation reservation cleanup and a successful retry.
- Expired reservation recovery and stale completion protection.
- A real SQL Server application-lock timeout, including no hint consumption.

The application-lock check deliberately holds the same transaction-owned `sp_getapplock` resource while the repository attempts to reserve; the repository's configured wait can make this check take about ten seconds.

## Migration-chain verification (separate destructive opt-in)

This path also creates a fresh disposable database and applies the existing EF Core migrations to it. It does not edit or regenerate migrations. It must be invoked separately:

```powershell
$env:CODYPLUS_HINT_SQL_CHECKS_SERVER = 'localhost'
dotnet run --project .\tests\CodyPlus.Authentication.Checks\CodyPlus.Authentication.Checks.csproj -c Release -- --coding-challenge-hints-migrations-sql-only --allow-create-coding-challenge-hints-test-db true
```

It verifies that all migrations known to the current model are applied in order and that `20261027180444_AddCodingChallengeHintHistory` is the final migration. The same local-host, explicit-creation, encryption, certificate-validation, and exact-database cleanup safeguards apply. This path is separate from the hint behavior tests and is not run by normal or offline checks.

## Offline checks

Offline Coding Challenge regressions remain separately selectable and do not connect to SQL Server or enter the Authentication HTTPS harness. They also validate accepted/rejected SQL targets and the constructed encryption/Integrated Security settings without opening a connection:

```powershell
dotnet run --project .\tests\CodyPlus.Authentication.Checks\CodyPlus.Authentication.Checks.csproj -c Release -- --offline-coding-challenge-checks
```

The SQL selectors are implemented for later use; they must not be run until SQL Server execution is explicitly approved.
