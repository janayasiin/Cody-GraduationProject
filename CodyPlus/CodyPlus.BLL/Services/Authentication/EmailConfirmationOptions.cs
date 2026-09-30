namespace CodyPlus.BLL.Services.Authentication;

public class EmailConfirmationOptions
{
    public const string SectionName = "EmailConfirmation";
    public string PublicBaseUrl { get; set; } = string.Empty;
}
