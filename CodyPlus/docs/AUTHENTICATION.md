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
32 bytes. A Development key has been generated in this project's .NET User
Secrets; no key is committed. Startup fails clearly if configuration is missing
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

JWTs use HS256 with these exact claims: sub (user ID), email, role (one per role),
jti (unique token ID), iat, nbf, exp, iss, aud. FullName is only in the response
DTO, not duplicated in the JWT. Validation checks signature/HS256, issuer,
audience, and expiration, with 30-second clock skew. Claim mapping is explicit:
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
7-day lifetime. The old token returns 401 on replay; replay does not revoke all
other sessions. Clients should serialize refresh calls. A failed refresh does
not delete the cookie, preventing a losing concurrent response from clearing
the successful response's new cookie.

Logout revokes the matching token and expires the cookie. It is current-session
logout, not logout from all devices. Existing access JWTs remain valid until
expiration (15 minutes plus up to 30 seconds skew); no JWT blacklist is added.
After logout, clients should discard their access token from memory.

## Cookie and deployment

Cookie: `codyplus_refresh_token`; HttpOnly=true; Secure=true in all environments;
SameSite=Strict; Path=/api/auth; Expires matches the refresh row; host-only (no
Domain). Deletion uses the same name/path/security attributes.

Development Swagger and API use the same HTTPS origin. No CORS policy is added
because no frontend origin has been chosen. A future React app on a different
origin must send `credentials: 'include'` for login/refresh/logout, and the API
must allow only that explicit origin with credentials (never wildcard origins).
Different origin does not always mean different site: if both are same-site
HTTPS hosts, Strict can remain. For genuinely cross-site deployment, changing
SameSite to None requires Secure=true and explicit CSRF protection/origin
validation for cookie-based session endpoints before enabling that deployment.
Do not use CORS alone as CSRF protection. Browser third-party-cookie policies
may still prevent cross-site cookies; a same-site deployment is preferable.

Production must keep HTTPS and Secure cookies, supply Jwt__Key via deployment
secrets/environment variables, and configure the appropriate issuer/audience.
Behind a reverse proxy, configure trusted forwarded headers/HTTPS termination
for that deployment. User Secrets are development storage, not a production
secret vault. Keep Swagger disabled outside Development.

## Swagger

The existing Microsoft OpenAPI generator remains. SwaggerExtensions adds an HTTP
Bearer security scheme and requirements only on authorized operations. Enter
only the JWT into Authorize; Swagger adds `Authorization: Bearer ...`.
Swagger authorization persistence is not enabled. Register/login/refresh/logout
remain anonymous; refresh/logout authenticate via their cookie as appropriate.

Temporary authentication-check endpoints have been removed after verification.
The session script checks JWT claims/signatures locally; it no longer tests
authorization middleware through disposable endpoints.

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
