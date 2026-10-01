# CodyPlus password recovery

The approved flow is email -> six-digit code -> verification -> one new password
-> Login. No ConfirmPassword, confirmation-email resend, external authentication,
or password-history rule was added. Existing registration, email confirmation,
JWT, refresh and logout methods are unchanged.

## API contract

All four routes are anonymous POST endpoints under `/api/auth`, with no-store
responses and standard API-controller model validation (400 for invalid DTOs).

| Route | Request JSON | Success |
| --- | --- | --- |
| `/forgot-password` | `{"email":"student@example.com"}` | 200 generic message below |
| `/resend-password-reset-code` | `{"email":"student@example.com"}` | Same 200 message |
| `/verify-password-reset-code` | `{"email":"student@example.com","code":"123456"}` | 200 `{"resetToken":"opaque-token","expiresAt":"UTC timestamp"}` |
| `/reset-password` | `{"resetToken":"opaque-token","newPassword":"new password"}` | 200 `{"message":"Your password has been reset. You can now sign in."}` |

Forgot/resend return exactly:
`{"message":"If your account is eligible, a password reset code will be sent. Please check your email."}`
for unknown, ineligible, eligible, cooldown and SMTP-failure cases. Eligible means
an existing email-confirmed account with a password that is not locked out.
This never silently confirms an email or unlocks an account.

Invalid/expired/used/superseded codes return 400 ProblemDetails with title
`Invalid or expired verification code.` Invalid/expired/used reset authorization
returns 400 ValidationProblemDetails. Weak passwords return Identity's safe
password-policy descriptions in that same 400 format. Unexpected verification
or reset failures return generic 500 ProblemDetails; no exception details are
returned or logged by the new endpoint code. Rate limiting returns 429.

The frontend should keep the reset token only in memory for the password-entry
step and discard it after success/expiration. It is a password-reset capability,
not a JWT or login session. Never place it in URLs, analytics or console logs.
Use HTTPS. Reset success does not automatically log in or issue session tokens.

## Security and persistence

`RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", InvariantCulture)`
generates exactly six ASCII digits, including leading zeros. The generator
retries if it happens to equal the immediately previous code. Codes expire in
10 minutes and are hashed using Identity PasswordHasher in explicit IdentityV3
mode: PBKDF2-HMAC-SHA512, 100,000 iterations, random 128-bit salt, 256-bit subkey.
The encoded hash embeds its salt/parameters. Identity's verifier performs the
secure comparison; raw codes are only kept briefly to compose the email.

Five incorrect attempts exhaust a code. A persisted one-minute cooldown covers
both issuance routes. An IP-based fixed-window limiter shares 20 requests per
10 minutes across the four new routes; no requests are queued. It does not
affect existing authentication routes. Resend after cooldown overwrites the
single current row, removing any previous code verification and reset token.

Successful code verification immediately makes that code unusable and issues
64 random bytes encoded as Base64url (86 characters). Only SHA-256 of this reset
authorization is stored. It expires 10 minutes after verification, is looked up
only by the reset endpoint in a separate table, and cannot authenticate as a
JWT or refresh token. Generation/hash helpers are reused from TokenService.

The flow captures the user's Identity security stamp. Verification and reset
reject it after a credential/security-stamp change. A GUID concurrency token is
changed on every flow write so simultaneous requests cannot both verify or
consume the same version. Resend conflicts remain generic; verification/reset
conflicts are rejected. Requests must use the normal scoped service/context.

Reset starts a database transaction, consumes the authorized flow, generates an
Identity password-reset token internally, and calls UserManager.ResetPasswordAsync.
Identity validates the existing password policy, hashes the new password and
updates its security stamp. All active refresh-token rows for that user are
revoked before commit. A policy or infrastructure failure rolls back everything;
the unexpired reset authorization may be retried with a compliant password.
The single row has now consumed both code and authorization. Existing JWTs keep
their current short lifetime; there is no access-token blacklist.

Generic responses do not guarantee indistinguishable timing: SMTP happens in
the request for eligible users. The IP limiter is in-process; the code attempt
limit/cooldown are database-backed. Before scaling out, coordinate edge limits
and configure only trusted proxy forwarding for the real client IP. Do not
enable request-body or token logging. Email delivery failure is safe but means
the user must wait for the cooldown and use Resend code.

## Migration

`20260929210650_AddPasswordResetChallenges` adds only `PasswordResetChallenges`:

| Column | SQL Server definition |
| --- | --- |
| UserId | nvarchar(450), primary key and FK to Users.Id, cascade on user deletion |
| CodeHash | nvarchar(256), required |
| CreatedAt / ExpiresAt | datetimeoffset, required |
| FailedAttempts | int, required |
| VerifiedAt / ConsumedAt | datetimeoffset, nullable |
| AuthorizationTokenHash | varchar(64), nullable, filtered unique index for non-null values |
| AuthorizationExpiresAt | datetimeoffset, nullable |
| SecurityStamp | nvarchar(256), required |
| Version | uniqueidentifier, required, application-managed concurrency token |

Up creates this table/index only. The generated Down removes only this new table
if explicitly rolled back; it was not run. Older migration files are unchanged.
This migration is part of the existing project history. The deployed authentication
flow has been manually verified. Isolated tests use a disposable SQLite database.
For a new Development database only, apply the existing migrations after checking
the effective DefaultConnection (do not point local tests at production):

```powershell
$env:ASPNETCORE_ENVIRONMENT = "Development"
dotnet ef database update --project CodyPlus.DAL --startup-project CodyPlus.PL
```

Use EF tooling compatible with .NET/EF Core 10. Automated checks do not apply
migrations or access the production database.

## Implementation reference

Feature files:
- BLL/Services/Authentication/AuthenticationService.PasswordReset.cs (same partial service)
- BLL/Services/Authentication/PasswordResetResult.cs
- BLL/Services/Email/Templates/PasswordResetCodeTemplate.cs (reuses CodyPlusEmailLayout)
- DAL/DTOs/Authentication/ForgotPasswordRequest.cs
- DAL/DTOs/Authentication/VerifyPasswordResetCodeRequest.cs
- DAL/DTOs/Authentication/VerifyPasswordResetCodeResponse.cs
- DAL/DTOs/Authentication/ResetPasswordRequest.cs
- DAL/Models/PasswordResetChallenge.cs
- DAL/Migrations/20260929210650_AddPasswordResetChallenges.cs and .Designer.cs
- PL/Extensions/PasswordResetRateLimitExtensions.cs
- tests/CodyPlus.Authentication.Checks/CodyPlus.Authentication.Checks.csproj and Program.cs
- docs/PASSWORD_RESET.md

Related integration points:
- BLL/Services/Authentication/AuthenticationService.cs: class becomes partial only
- BLL/Services/Authentication/IAuthenticationService.cs: three reset operations
- DAL/Data/ApplicationDbContext.cs: reset DbSet/mapping
- DAL/Migrations/ApplicationDbContextModelSnapshot.cs: generated reset mapping
- PL/Controllers/AuthController.cs: four routes, thin safe response handling
- PL/Program.cs: register and enable the reset-only rate limiter

Prefixes BLL/DAL/PL above mean CodyPlus.BLL/CodyPlus.DAL/CodyPlus.PL.
No application package or configuration/secret changes. The separate test runner
references Microsoft.EntityFrameworkCore.Sqlite 10.0.6 and pins its test-only native
SQLitePCLRaw.lib.e_sqlite3 dependency to 2.1.12 to avoid the 2.1.11 audit warning.
No new service DI registration is required: existing IAuthenticationService maps
to the extended scoped AuthenticationService. IEmailSender remains unchanged.

## Verification

The checks project is included in CodyPlus.slnx and built with the solution.
Run `dotnet run --project tests/CodyPlus.Authentication.Checks` explicitly.
It hosts the real controller/Identity services locally with captured
mail and an isolated SQLite database. It prints check names, never secret values,
and removes its own temporary database on completion. No real emails are sent.

Verified HTTP results: Register 201, duplicate 400, unconfirmed Login 401,
confirm-email 200, confirmed Login 200, known/unknown forgot 200 with identical
body, malformed/wrong/used code 400, correct code 200, unauthorized reset 400,
weak password 400, valid reset 200, token replay 400, old-password Login 401,
new-password Login 200, resend 200, SMTP failure 200, rate limit 429.

Also verified: six digits, hash-only storage, encoded HTML, code/token expiration,
five-guess cap, cooldown, old-code and old-authorization invalidation after resend,
verification alone does not reset password, weak-password rollback/retry,
refresh-token revocation, exactly one winner for concurrent verification/reset,
User-only registration and unchanged isolated Admin credentials/role/confirmation.
Existing real seeded Admin data was not accessed or modified by these tests.

The OpenAPI package security update resolves Microsoft.OpenApi to 2.7.5; the
previous NU1903 warning is resolved.
Real Gmail and deployed authentication have also been manually verified by the
project owner; they are not exercised by the isolated automated checks.
