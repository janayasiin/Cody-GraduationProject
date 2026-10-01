# CodyPlus email confirmation

The temporary `/api/email-check/send` endpoint has been removed. The existing
IEmailSender/EmailSender/EmailSettings and MailKit infrastructure is reused.
Temporary authentication verification routes have also been removed.

## Flow and responses

1. POST `/api/auth/register` validates the existing DTO, creates the Identity
   user, and assigns only User within a database transaction.
2. The transaction is committed and disposed before any SMTP work.
3. UserManager.GenerateEmailConfirmationTokenAsync creates an Identity Data
   Protection token. Its UTF-8 bytes are Base64url-encoded for the URL, and query
   parameters are URI-escaped. There is no custom token table or migration.
4. The existing IEmailSender sends the CodyPlus verification template. Register
   returns 201 with id, fullName, email, and a safe message field explaining
   that verification is required. Tokens are never returned in JSON.
5. If delivery fails, Register still returns 201: the account is already saved.
6. GET `/api/auth/confirm-email?userId=...&token=...` decodes the token and calls
   UserManager.ConfirmEmailAsync. Success returns a responsive HTML page with
   HTTP 200. Invalid, expired, malformed, unknown-user, and already-used links
   return the same safe failure HTML with HTTP 400. Unexpected failures also
   use safe HTML, not exception details. Pages set no-store and no-referrer and
   load no external scripts/assets.
7. Login checks EmailConfirmed after verifying credentials. Correct credentials
   with unconfirmed email get 401, `Please verify your email before signing in.`
   Unknown email/wrong password retain the existing generic 401. Confirmed users
   receive the existing JWT/refresh cookie response. Refresh also refuses an
   unconfirmed account, so an old session cannot bypass the rule.

Identity token providers are registered with AddDefaultTokenProviders and a
24-hour DataProtectionTokenProviderOptions lifetime. A successfully confirmed
account rejects subsequent uses of confirmation links.

## Admin and existing users

The trusted configured Admin seed creates new Admins with EmailConfirmed=true.
When it encounters the existing seeded Admin role member, it confirms that
account through UserManager.UpdateAsync if needed, without changing password,
email, full name, or roles. Identity may update its internal concurrency stamp.
No public endpoint can perform this Admin bypass.

Seed implementations live in CodyPlus.DAL/SeedData. IdentitySeedExtensions in PL
runs roles before the Admin within a scoped startup operation, only when
IdentitySeed:Enabled is true. Seed credentials remain in external configuration.
Ordinary pre-existing unconfirmed users are not silently marked confirmed.

## Configuration and deployment

Development appsettings.Development.json contains only this non-secret URL:

```json
"EmailConfirmation": {
  "PublicBaseUrl": "https://localhost:7219"
}
```

For MonsterASP/Production set the environment variable
`EmailConfirmation__PublicBaseUrl=https://your-api-host` (use the actual public
backend URL). Startup validation requires an absolute HTTPS URL without user
credentials, query parameters, or fragments. Links never use an untrusted Host
header. Existing EmailSettings credentials remain in User Secrets/deployment
secrets; none are copied into source.

Identity's Data Protection key ring must be persisted across deployment/restart
and shared when using multiple instances, with consistent application identity.
DataProtectionExtensions uses application name CodyPlus and persists keys at
Path.Combine(ContentRootPath, "..", "Private", "dataprotection-keys"). Preserve
that private directory across publishing and restrict its filesystem permissions.
Losing the key ring invalidates outstanding confirmation links. Data Protection
keys are distinct from the JWT signing key. Do not capture confirmation query
strings in reverse-proxy/access logs or analytics: the URL contains the bearer
confirmation token. Existing application Microsoft.AspNetCore logging remains
at Warning and confirmation code does not log tokens, URLs, or email bodies.

## Templates and verification

BLL Services/Email/Templates/CodyPlusEmailLayout.cs provides reusable email-safe
table layout and inline styles. EmailConfirmationTemplate.cs supplies greeting,
Verify Email button, fallback URL, expiration text, and ignore notice. User names
and URLs are HTML-encoded. Future email templates can reuse the layout without
putting HTML into controllers. PL Pages/EmailConfirmationPage.cs owns the safe
success/failure web pages.

Historical verification from the original captured-email harness included:
registration/role assignment, closed transaction before SMTP, escaped user name,
blocked unconfirmed login, valid confirmation, invalid/malformed/missing/expired/
used token handling, confirmed login, SMTP-failure handling, and existing Admin seed repair
without password/role changes. No real email or Development database was used
by those isolated checks. Current automated regression checks live in
tests/CodyPlus.Authentication.Checks and run without real email or production data.

For a real end-to-end session test with an address you control:

```powershell
python tools/verify_authentication.py --email "an-unregistered-address-you-control@example.com"
```

The script checks that login is blocked, then waits for you to click the
verification link before running the existing JWT/refresh/logout checks.
The URL's localhost host is reachable only on the development computer; use a
proper public HTTPS backend URL when testing from another device.

No application packages, database entities, or migrations were added for this
feature. The subsequently implemented password recovery flow is documented in PASSWORD_RESET.md.
