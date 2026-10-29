using System.ComponentModel.DataAnnotations;

namespace CodyPlus.DAL.DTOs.CodingChallenges;

public class CodingChallengeHintRequest
{
    [Required]
    public Guid? RequestId { get; set; }

    [Required]
    [StringLength(20000, MinimumLength = 1)]
    public string SourceCode { get; set; } = string.Empty;
}
