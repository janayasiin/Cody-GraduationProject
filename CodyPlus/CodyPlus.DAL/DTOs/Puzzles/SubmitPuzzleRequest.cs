using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace CodyPlus.DAL.DTOs.Puzzles;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public class SubmitPuzzleRequest
{
    [Required, MinLength(2), MaxLength(100)]
    public List<Guid> OrderedBlockIds { get; set; } = [];
}
