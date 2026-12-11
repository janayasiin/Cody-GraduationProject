# Authentication response codes

This additive contract preserves existing routes, HTTP statuses, messages, titles,
validation errors, cookies, and session DTOs. HTTP status still determines whether
the backend accepted a request. Use the structured fields below for localization;
do not match English messages. Clients should tolerate unknown future codes.

## Registration

HTTP 201 still returns `id`, `fullName`, `email`, and `message`, and now also returns
`confirmationEmailSent` (boolean). Both values mean the account was created and
still requires verification. `true` means sending completed successfully; it does
not guarantee inbox delivery. `false` means sending failed; it does not mean
registration failed. `POST /api/auth/resend-confirmation-email` accepts an `email`
and returns HTTP 200 with `code: CONFIRMATION_EMAIL_REQUESTED` and a generic
message. Unknown accounts, already-confirmed accounts, per-email cooldowns and
email-delivery failures receive the same public response; it does not confirm
delivery. Invalid request fields return 400 `VALIDATION_FAILED`; the separate
per-IP rate limiter can return 429 without a custom JSON code.

## Problems and validation

JSON ProblemDetails responses add a top-level string `code` (serialized from a
ProblemDetails extension). Existing `title`, `status`, `type`, and other fields remain.

Registration and password-reset service validation failures add:

```json
{
  "status": 400,
  "code": "VALIDATION_FAILED",
  "errorCodes": ["EMAIL_ALREADY_EXISTS"],
  "errors": { "Registration": ["An account with this email already exists."] }
}
```

`errorCodes` is a distinct list, not positionally paired with the legacy error
messages. Framework model-validation/binding failures use `VALIDATION_FAILED`
and retain their field-keyed `errors`; they do not add `errorCodes`. This includes
missing fields, invalid email syntax, mismatched passwords, malformed JSON, and
incorrect OTP/reset-token format. The frontend may show a localized generic
validation message and highlight those fields, without parsing their messages.

## Public code catalog

| Code | When returned |
|---|---|
| `INVALID_CREDENTIALS` | Login 401 for unknown account, wrong password, or lockout; same generic title |
| `EMAIL_NOT_VERIFIED` | Login 401 only after correct credentials for an unconfirmed account |
| `VALIDATION_FAILED` | Authentication model/binding validation or Register/ResetPassword service validation, HTTP 400 |
| `EMAIL_ALREADY_EXISTS` | Register validation `errorCodes`: duplicate email/username |
| `INVALID_EMAIL` | Identity rejects email/username; validation `errorCodes` (DTO email-format rejection uses generic model validation above) |
| `PASSWORD_TOO_SHORT` | Identity minimum-length validation `errorCodes` |
| `PASSWORD_REQUIRES_NON_ALPHANUMERIC` | Identity symbol requirement `errorCodes` |
| `PASSWORD_REQUIRES_DIGIT` | Identity digit requirement `errorCodes` |
| `PASSWORD_REQUIRES_LOWER` | Identity lowercase requirement `errorCodes` |
| `PASSWORD_REQUIRES_UPPER` | Identity uppercase requirement `errorCodes` |
| `PASSWORD_REQUIRES_UNIQUE_CHARS` | Identity distinct-character requirement `errorCodes`, if reported by the existing policy |
| `INVALID_SESSION` | Refresh 401: missing, invalid, expired, revoked, or otherwise ineligible session |
| `INVALID_CSRF_TOKEN` | Login/refresh/logout 400 for invalid cookie/request-token pair |
| `PASSWORD_RESET_REQUESTED` | Forgot/resend 200 for every outcome, including unknown accounts, cooldown, and delivery failure; does not assert email delivery |
| `CONFIRMATION_EMAIL_REQUESTED` | Resend-confirmation 200 generic response, including unknown/already-confirmed accounts, cooldown and delivery failure; does not assert email delivery |
| `INVALID_RESET_CODE` | Verify-code 400 for rejected/expired/used code or ineligible account; no reason is disclosed |
| `INVALID_RESET_AUTHORIZATION` | Reset-password validation `errorCodes`: invalid/expired/used authorization or ineligible/concurrent flow |
| `PASSWORD_RESET_COMPLETED` | Reset-password 200; existing message retained |
| `AUTH_OPERATION_FAILED` | Existing caught 500 failures; also safe fallback in validation `errorCodes` for unmapped Identity errors |

Password requirements remain enforced by Identity. Allowed validation codes are
mapped explicitly; arbitrary internal Identity codes are never forwarded. Existing
password-requirement messages remain available for compatibility.

## Unchanged responses and security

- Successful login/refresh keep exactly their existing session response fields.
- Successful reset-code verification keeps `resetToken` and `expiresAt`.
- Successful logout remains 204 with no body.
- CSRF bootstrap keeps `requestToken` and its existing cookie.
- Confirm-email remains the existing HTML page with 200/400, not a JSON API.
- Rate limiting remains HTTP 429; no additional code/body is needed.
- JWT, refresh rotation/revocation, CSRF validation, CORS, confirmation tokens,
  OTP/reset algorithms, and all authentication decisions are unchanged.

No existing response fields were removed or renamed. Consumers that enforce an
exact JSON property allowlist must permit the new additive fields.

Verification: `tests/CodyPlus.Authentication.Checks` exercises these contracts
using captured email and an isolated SQLite database. The separate Python tool
uses a real Development API/email and is not needed for isolated verification.
