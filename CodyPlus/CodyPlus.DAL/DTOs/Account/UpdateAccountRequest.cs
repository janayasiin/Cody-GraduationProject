using System.ComponentModel.DataAnnotations;

namespace CodyPlus.DAL.DTOs.Account;

public class UpdateAccountRequest : IValidatableObject
{
    [Required]
    public string FullName { get; set; } = string.Empty;
    public string? Bio { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (string.IsNullOrWhiteSpace(FullName) || FullName.Trim().Length > 100)
        {
            yield return new ValidationResult("Full name is required and must not exceed 100 characters.", [nameof(FullName)]);
        }
        if (Bio?.Trim().Length > 200)
        {
            yield return new ValidationResult("Biography must not exceed 200 characters.", [nameof(Bio)]);
        }
    }
}
