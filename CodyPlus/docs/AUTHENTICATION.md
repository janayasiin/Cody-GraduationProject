# CodyPlus authentication sessions

Project references remain PL -> BLL -> DAL. Register is preserved. The existing
AuthenticationService now also performs login, refresh, and logout. Identity
continues to validate/hash passwords; TokenService handles only session tokens.

## Run locally

Use the HTTPS launch profile (Secure cookies require HTTPS):

```powershell
dotnet build CodyPlus.slnx
dotnet run --project CodyPlus.PL --launch-profile https
```

Swagger: https://localhost:7219/swagger/index.html

Safe JWT defaults in appsettings.json: issuer `CodyPlus`, audience
`CodyPlus.Client`, access lifetime 15 minutes, refresh lifetime 7 days.
`Jwt:Key` must be a Base64-encoded cryptographically random key of at least
32 bytes. Supply your own Development key through this project's .NET User
Secrets; a clone does not include a usable signing key. Startup fails clearly if configuration is missing
or invalid. Do not print/list secrets or log request bodies, tokens, or cookies.

For a fresh development machine, generate/store the key without printing it:

```powershell
$bytes = New-Object byte[] 32
$rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
$rng.GetBytes($bytes)
$rng.Dispose()
@{ 'Jwt:Key' = [Convert]::ToBase64String($bytes) } | ConvertTo-Json -Compress | dotnet user-secrets set --project CodyPlus.PL
```

Do not run this merely to start an already-configured project: replacing the key
invalidates existing access tokens. Existing Admin seed settings are unchanged.
Tests run with `--IdentitySeed:Enabled=false` to avoid seeding side effects.

## Endpoints and flow

| Endpoint | Result |
| --- | --- |
| POST /api/auth/register | Existing 201 safe user DTO, 400 validation/duplicate |
| POST /api/auth/login | 200 safe session DTO + refresh cookie; 400 invalid DTO; 401 generic credentials failure |
| POST /api/auth/refresh | 200 new safe session DTO + rotated cookie; 401 missing/invalid/expired/revoked token |
| POST /api/auth/logout | 204 and expired cookie, including missing/invalid/already-revoked tokens |

Unexpected infrastructure errors return generic 500 ProblemDetails. Login and
refresh responses contain only accessToken, expiresAt, and user (id, fullName,
email, roles). No raw refresh value, hash, or Identity internals are serialized.
Session responses set Cache-Control: no-store.

Login finds the user by email and verifies the password through UserManager.
Unknown users and incorrect passwords both get `Invalid email or password.`
After correct password verification, unconfirmed users get a 401 asking them to
verify their email. Register now returns id, fullName, email, and a safe message
explaining email verification. See EMAIL_CONFIRMATION.md.
Locked-out users are denied. Roles are read from Identity; no role comes from
the login/registration request. Existing lockout behavior is not redesigned.

JWTs use HS256 with these claims: sub (user ID), email, role (one per role),
jti (unique token ID), sst (security stamp), iat, nbf, exp, iss, aud. FullName is only in the response
DTO, not duplicated in the JWT. Validation checks signature/HS256, issuer,
audience, and expiration, with 30-second clock skew. The validated subject must
still exist, be active and have a matching current security stamp. Claim mapping is explicit:
name=sub, roles=role. UseAuthentication precedes UseAuthorization.

Refresh tokens use 64 bytes from RandomNumberGenerator, encoded as Base64url
(86 characters). SHA-256 over the raw value's UTF-8 bytes produces the stored
64-character uppercase hexadecimal hash. High-entropy random tokens do not
require a password KDF. Raw values are held only briefly in memory and sent in
the HttpOnly cookie. AuthenticationSession is internal service output, not an
API DTO; its cookie fields also have JsonIgnore as defense in depth.

Refresh checks hash, user existence, lockout, expiry, and revocation. Within one
transaction, a conditional UPDATE revokes the still-active old row, sets its
replacement hash, and inserts the replacement. Exactly one concurrent refresh
can win. Failure rolls back the entire rotation. Each replacement gets a fresh
configured refresh lifetime (7 days by default). The old token returns 401 on replay; replay does not revoke all
other sessions. Clients should serialize refresh calls. A failed refresh does
not delete the cookie, preventing a losing concurrent response from clearing
the successful response's new cookie.

Refresh and Logout use the same transaction-owned SQL Server application lock
for an account. Only the selected session chain is revoked; unrelated sessions remain.
Logout follows replacement links from the presented token, including rotated ancestors,
and expires the cookie. It is current-session
logout, not logout from all devices. Existing access JWTs remain valid until
expiration (15 minutes by default plus up to 30 seconds skew), subject to current
account/security-stamp checks; no JWT blacklist is added.
After logout, clients should discard their access token from memory.

Atomic persistence does not guarantee cookie delivery or response ordering. A lost
replacement cookie can require a new login. Coordinate refresh/login/logout across
tabs and ignore stale asynchronous results; do not interpret network errors, CSRF
400, rate limits or temporary server errors as proof of permanent session loss.
See [security boundaries](SECURITY.md#refresh-logout-and-csrf).

## Cookie and deployment

Cookie: `codyplus_refresh_token`; HttpOnly=true; Secure=true in all environments;
SameSite=None; Path=/api/auth; Expires matches the refresh row; host-only (no
Domain). Deletion uses the same name/path/security attributes.

The Frontend CORS policy allows exactly http://localhost:5173 with credentials,
any method and any header. Browser third-party-cookie policies can still block
cookies between localhost and https://codyplus.runasp.net, even with SameSite=None.
Use an appropriate same-site hosting arrangement if that browser restriction applies.

## React session requests and CSRF

GET `/api/auth/csrf` with `credentials: "include"` returns `{ "requestToken": "..." }`
and sets `__Host-codyplus_csrf`, an HttpOnly, Secure, SameSite=None, host-only
session cookie with Path=/. The response is no-store. JavaScript reads only the
request token from JSON; both cookies remain HttpOnly. Keep that request token
in memory, never log it. Re-fetch on page load or after a CSRF validation failure.

Send the request token as `X-CSRF-TOKEN` with credentials enabled for login,
refresh and logout. A scoped API authorization filter calls the built-in
IAntiforgery.ValidateRequestAsync before any action logic. A missing, malformed,
or mismatched cookie/request-token pair returns safe 400 ProblemDetails. Login
is protected against login CSRF as well as refresh/logout session operations.
The tokens use the existing Data Protection configuration; no additional persistence
or JWT change is introduced by CSRF. A hostile origin cannot read the bootstrap JSON under
the restricted CORS policy, and a token from its own cookie does not match yours.

Do not attach Authorization to csrf/login/refresh/logout requests. These session
requests do not need a JWT. Antiforgery tokens are bound to the current principal;
mixing anonymous bootstrap with authenticated Bearer requests can invalidate them.
Use a separate client or omit the global JWT interceptor for these four routes.

```javascript
const api = "https://codyplus.runasp.net";
const csrfResponse = await fetch(`${api}/api/auth/csrf`, {
  credentials: "include", cache: "no-store"
});
if (!csrfResponse.ok) throw new Error("Could not initialize session protection.");
const { requestToken } = await csrfResponse.json();

// Login: JSON credentials plus CSRF header and browser-managed cookies.
await fetch(`${api}/api/auth/login`, {
  method: "POST", credentials: "include",
  headers: { "Content-Type": "application/json", "X-CSRF-TOKEN": requestToken },
  body: JSON.stringify({ email, password })
});

// Refresh and logout: no body and no Authorization header required.
await fetch(`${api}/api/auth/refresh`, {
  method: "POST", credentials: "include",
  headers: { "X-CSRF-TOKEN": requestToken }
});
await fetch(`${api}/api/auth/logout`, {
  method: "POST", credentials: "include",
  headers: { "X-CSRF-TOKEN": requestToken }
});
```

Check every response status in the frontend. A CSRF failure is 400; an invalid
refresh session remains 401 after successful CSRF validation. Logout remains
204 for valid-CSRF requests, including already logged-out clients. A JWT Bearer
token cannot replace the CSRF header. No new CSRF requirement is applied to
registration, email confirmation, or the OTP/password-reset endpoints.

Production must keep HTTPS and Secure cookies, supply Jwt__Key via deployment
secrets/environment variables, and configure the appropriate issuer/audience.
Behind a reverse proxy, configure trusted forwarded headers/HTTPS termination
for that deployment. User Secrets are development storage, not a production
secret vault. Swagger is currently temporarily enabled in Production for testing.

## Swagger

The existing Microsoft OpenAPI generator remains. SwaggerExtensions adds an HTTP
Bearer security scheme and requirements only on authorized operations. Enter
only the JWT into Authorize; Swagger adds `Authorization: Bearer ...`.
Swagger authorization persistence is not enabled. Register/login/refresh/logout
remain anonymous; refresh/logout authenticate via their cookie as appropriate.
For Swagger session tests, first execute GET /api/auth/csrf, copy requestToken,
then paste it into the X-CSRF-TOKEN header field of login/refresh/logout. The
same-origin browser sends both HttpOnly cookies automatically. The existing
Swagger UI setup and Bearer Authorize scheme are unchanged; the header field
comes from controller parameter metadata. Authorize alone does not satisfy CSRF.

Temporary authentication-check endpoints have been removed after verification.
The separate operator script checks JWT claims/signatures locally. Current isolated
HTTP/JWT regression suites also exercise authorization middleware; the removed
temporary endpoints are not part of the public API.

## Database

Migration `20260929164347_AddRefreshTokens` adds only RefreshTokens:

| Column | SQL type / constraints |
| --- | --- |
| Id | uniqueidentifier, primary key |
| TokenHash | varchar(64), required, unique index |
| UserId | nvarchar(450), required, indexed FK to Users.Id, cascade delete |
| CreatedAt | datetimeoffset, required |
| ExpiresAt | datetimeoffset, required |
| RevokedAt | datetimeoffset, nullable |
| ReplacedByTokenHash | varchar(64), nullable |

Existing InitialIdentity and RenameIdentityTables migrations were not changed.
No raw refresh-token column exists. Revoked/expired rows are retained for now;
automatic cleanup and session-management UI are outside this step.

## Verification

The solution includes tests/CodyPlus.Authentication.Checks, an isolated HTTPS
regression runner with captured email and a disposable SQLite database. Run:

```powershell
dotnet run --project tests/CodyPlus.Authentication.Checks
```

It does not send real emails or access production data. The following Python
script is a separate operator-run check against Development SQL Server and
sends a real confirmation email to the provided address.

Start the Development API with seeding disabled, then use Python 3:

```powershell
dotnet run --project CodyPlus.PL --launch-profile https -- --IdentitySeed:Enabled=false
# In a second terminal:
python tools/verify_authentication.py --email "an-unregistered-address-you-control@example.com"
```

The script requires sqlcmd, the existing LocalDB CodyPlusDb, and the configured
Admin credentials/JWT key in User Secrets. It deliberately bypasses certificate
validation only for the fixed localhost URL in this test script. It never
prints secret/token values. It sends a real confirmation email to the supplied
address and pauses until you click Verify Email and press Enter. It creates a test student, modifies
only one of that student's refresh expiry timestamps to test expiry, and leaves
the test student/expired or revoked token rows for inspection. All sessions it
creates are logged out. It checks an opaque Admin fingerprint before/after.

Historical end-to-end verification (including the now-removed authorization checks): Register 201; duplicate/mismatch/invalid email/weak password 400;
user and Admin login 200; wrong password/unknown email 401; invalid login 400;
missing JWT 401; valid User 200; User on Admin route 403; Admin on Admin route
200; bad signature/issuer/audience/expired JWT 401; valid refresh 200; replay,
missing/invalid/expired refresh 401; concurrent refresh exactly 200 + 401;
logout and repeated/missing/invalid/expired-cookie logout 204; refresh after
logout 401; hash-only persistence; safe response fields; cookie flags; no Admin
changes. Swagger Authorize was also exercised in the browser: it sent the
Bearer header and the protected route returned 200; browser logout returned 204.

Packages added: Microsoft.AspNetCore.Authentication.JwtBearer 10.0.6 (PL) and
System.IdentityModel.Tokens.Jwt 8.23.0 (BLL). Microsoft.AspNetCore.OpenApi was subsequently updated to 10.0.11, resolving Microsoft.OpenApi 2.7.5. The NU1903 warning is resolved.
