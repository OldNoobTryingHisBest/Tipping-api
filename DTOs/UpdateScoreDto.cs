namespace TippingApp.Api.DTOs;

public class UpdateScoreDto
{
    public int HomeScore90 { get; set; }
    public int AwayScore90 { get; set; }

    public int? HomeScoreET { get; set; }
    public int? AwayScoreET { get; set; }

    public int? HomeScorePen { get; set; }
    public int? AwayScorePen { get; set; }
}
