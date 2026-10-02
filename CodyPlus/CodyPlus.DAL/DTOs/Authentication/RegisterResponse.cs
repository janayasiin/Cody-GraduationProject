namespace CodyPlus.DAL.DTOs.Authentication;

public class RegisterResponse
{
    public string Id { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public bool ConfirmationEmailSent { get; set; }
}
