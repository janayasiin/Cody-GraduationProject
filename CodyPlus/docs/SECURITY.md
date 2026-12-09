# Security design and boundaries

[Project overview](../../README.md) · [Authentication contract](AUTHENTICATION.md) · [Battle](CODING_BATTLE.md)

This document describes implemented safeguards and their limits. It is not a security certification or a claim of comprehensive penetration testing.

## Application authentication

ASP.NET Core Identity hashes and validates passwords. Application JWT validation checks signature, issuer, audience, expiration and algorithm. Validated subjects are checked against the current account, deactivation state and security stamp. Protected actions obtain account identity from the principal, not a request-supplied student ID.

Admin management and dashboard controllers require the `Admin` role. Email confirmation routes are separate token-based public workflows, not anonymous management APIs. Account/password workflows retain confirmation and reset-token validation. Admin-created students receive the `User` role, an Identity-hashed temporary password and an email confirmation requirement; deactivation is soft, not permanent deletion.

Registration names are bounded to 100 characters, relevant email inputs to 256 and password inputs to 1,024. The auth controller has a 16 KiB body limit. The global exception handler preserves HTTP 413 for an oversized request rather than converting it to 500; ordinary validation uses its existing 400 response contract. These bounds do not change Identity's password-complexity policy or rewrite existing accounts.

## Refresh, logout and CSRF

Refresh tokens are opaque values; SQL stores their hashes, revocation state and replacement links. SQL Server transaction-owned application locks coordinate Refresh and Logout for the relevant user's token operations; logout traverses the presented session's replacement chain, not unrelated sessions. Conditional rotation and transaction rollback protect one-time use and persistence integrity. The SQLite test path is not proof of SQL Server lock semantics; SQL Server-specific regressions are recorded separately.

The refresh cookie is `codyplus_refresh_token`: HttpOnly, Secure, SameSite=None, host-only, Path `/api/auth`, with expiry matching the refresh record. The antiforgery cookie is `__Host-codyplus_csrf`: HttpOnly, Secure, SameSite=None, host-only, Path `/`, session lifetime. Login, refresh and logout require the request token from `GET /api/auth/csrf` in `X-CSRF-TOKEN` and browser-managed cookies. These session endpoints do not require a Bearer JWT. Ordinary Bearer-only Admin operations do not gain a CSRF requirement merely because they write data.

The source CORS policy permits `http://localhost:5173` with credentials and any method/header. This is not proof that any other frontend origin is accepted. Browser third-party-cookie policy can block otherwise correct cross-origin requests.

Database atomicity cannot guarantee cookie delivery or response ordering. A replacement cookie lost after commit can require a new login. Frontends need single-flight refresh, cross-tab coordination and protection against stale login/refresh/logout results. Logout revokes the refresh chain; it does not blacklist an already-issued application JWT. Do not represent these limits as solved by mocked browser tests.

## Dedicated Battle authentication

The `CodingBattleBearer` scheme uses a separate signing key, audience, token type and purpose. Battle credentials cannot authorize ordinary REST APIs; application JWTs cannot authorize the Hub. The ceiling is 400 seconds, capped by the parent application's expiration. The bounded registry atomically reserves negotiation and binds a token to one connection; spent credentials remain unusable until expiration/cleanup.

Only negotiated header-authenticated Long Polling is accepted. Query authentication, WebSockets and SSE are rejected, avoiding access-token placement in IIS query logs. Negotiation and transport requests enforce ownership. Database-backed account validation has bounded admission, reserved cleanup capacity and timeouts; a late non-cooperative operation retains its permit/scope until its actual completion rather than creating unbounded background work.

Origin checks accept the trusted API origin and existing development frontend; they do not allow arbitrary origins. Authentication, authorization and transport failures can be empty HTTP responses. The frontend must not assume every failure is JSON.

Enabled Battle startup fails if the separate key is invalid, equal to the application key or the credential domain is misconfigured. Disabled startup does not require the Battle key. See the [Battle guide](CODING_BATTLE.md) for lifecycle requirements.

## Execution, AI and logging

Student C++ is submitted to a reviewed external sandbox service, never executed within the application process. Clients cannot choose execution limits, language IDs or provider submission tokens. Bounded provider responses, deadlines and status mapping protect the integration boundary, but do not certify the provider's sandbox.

Evaluate rejects truncated stdout even if its preview matches expected output. Run keeps bounded previews. Structural recognizers check approved curriculum patterns; they are not complete C++ parsers or general semantic proofs.

Gemini hints receive the public topic/statement and submitted code, not hidden tests or account credentials. Hint-output heuristics are not a guarantee that a generative model never reveals a solution. Battle executes only trusted template-rendered code, never model-authored source. Credentials must remain in User Secrets/deployment secret storage, not committed configuration or request URLs.

Default HTTP factory loggers are removed only for the execution client in both registration paths. Factory-level checks verify absence of sensitive execution values while preserving custom sanitized diagnostics and unrelated clients. This does not disable or audit separate host, provider, proxy or tracing logs. Operational Battle diagnostics use sanitized reason codes.

## Remaining boundaries

- Puzzle/Game/Quiz verification and lesson playback are trusted frontend inputs; server-side workflow enforcement is separate from answer/playback authenticity.
- Multiple concurrent initial Evaluates can duplicate execution quota, though persistence prevents duplicate XP.
- Rate limits, shared-provider quotas and single-process room bounds are not a measured public capacity guarantee.
- Refresh history is retained; unlimited historical-session performance was not established.
- In-flight provider/email outcomes can be uncertain. Refetch authoritative state before repeating a write; email-delivery failure may occur after an Admin account or pending email change is persisted.
- Battle has no automatic reconnect or persistent recovery. Account/authentication failures and outages can prevent control requests from reaching coordinator handlers; bounded server cleanup is a fallback, not guaranteed immediate client-directed cleanup.

## Implementation references

- [JWT validation](../CodyPlus.PL/Extensions/JwtExtensions.cs) and [session service](../CodyPlus.BLL/Services/Authentication/AuthenticationService.cs)
- [Auth input bounds](../CodyPlus.PL/Controllers/AuthController.cs) and [exception handling](../CodyPlus.PL/ExceptionHandling/GlobalExceptionHandler.cs)
- [Battle JWT configuration](../CodyPlus.PL/Extensions/BattleJwtExtensions.cs), [registry](../CodyPlus.BLL/Services/CodingBattle/BattleTokenRegistry.cs), [authentication guard](../CodyPlus.BLL/Services/CodingBattle/BattleAuthenticationGuard.cs) and [transport security](../CodyPlus.PL/Hubs/BattleTransportSecurity.cs)
- [Execution client](../CodyPlus.BLL/Services/CodingChallenges/Judge0Client.cs) and [evaluation service](../CodyPlus.BLL/Services/CodingChallenges/CodingChallengeService.cs)
