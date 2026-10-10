namespace CodyPlus.DAL.DTOs.Stages;

public class StageDetailsResponse : StageResponse
{
    public List<StageActivityResponse> Activities { get; set; } = [];
}
