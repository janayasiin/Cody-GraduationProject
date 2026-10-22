using System.ComponentModel.DataAnnotations;

namespace CodyPlus.DAL.DTOs.CodingChallenges;

public class RunCodeRequest
{
    [Required]
    [StringLength(20000, MinimumLength = 1)]
    public string SourceCode { get; set; } = string.Empty;

    [StringLength(4000)]
    public string? Stdin { get; set; }
}
