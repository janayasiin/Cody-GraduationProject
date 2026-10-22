namespace CodyPlus.DAL.DTOs.CodingChallenges;

public class CodeRunResponse
{
    public string Status { get; set; } = string.Empty;
    public string? Stdout { get; set; }
    public string? Stderr { get; set; }
    public string? CompileOutput { get; set; }
    public string? ExecutionTime { get; set; }
    public int? MemoryKb { get; set; }
}
