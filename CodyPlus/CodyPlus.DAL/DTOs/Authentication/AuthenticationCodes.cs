namespace CodyPlus.DAL.DTOs.Authentication;

// Public API values: keep these stable independently of display text.
public static class AuthenticationCodes
{
    public const string InvalidCredentials = "INVALID_CREDENTIALS";
    public const string EmailNotVerified = "EMAIL_NOT_VERIFIED";
    public const string EmailAlreadyExists = "EMAIL_ALREADY_EXISTS";
    public const string InvalidEmail = "INVALID_EMAIL";
    public const string ValidationFailed = "VALIDATION_FAILED";
    public const string PasswordTooShort = "PASSWORD_TOO_SHORT";
    public const string PasswordRequiresNonAlphanumeric = "PASSWORD_REQUIRES_NON_ALPHANUMERIC";
    public const string PasswordRequiresDigit = "PASSWORD_REQUIRES_DIGIT";
    public const string PasswordRequiresLower = "PASSWORD_REQUIRES_LOWER";
    public const string PasswordRequiresUpper = "PASSWORD_REQUIRES_UPPER";
    public const string PasswordRequiresUniqueChars = "PASSWORD_REQUIRES_UNIQUE_CHARS";
    public const string InvalidSession = "INVALID_SESSION";
    public const string InvalidCsrfToken = "INVALID_CSRF_TOKEN";
    public const string PasswordResetRequested = "PASSWORD_RESET_REQUESTED";
    public const string ConfirmationEmailRequested = "CONFIRMATION_EMAIL_REQUESTED";
    public const string InvalidResetCode = "INVALID_RESET_CODE";
    public const string InvalidResetAuthorization = "INVALID_RESET_AUTHORIZATION";
    public const string PasswordResetCompleted = "PASSWORD_RESET_COMPLETED";
    public const string OperationFailed = "AUTH_OPERATION_FAILED";
}
