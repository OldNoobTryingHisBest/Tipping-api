namespace TippingApp.Api.Models;


public class PredictionDto
{
    public int ParticipantId { get; set; }
    public int MatchId { get; set; }

    public int? PredictedHomeScore { get; set; }
    public int? PredictedAwayScore { get; set; }

    public int? PredictedHomeScoreET { get; set; }
    public int? PredictedAwayScoreET { get; set; }

    public int? PredictedHomeScorePen { get; set; }
    public int? PredictedAwayScorePen { get; set; }
}

