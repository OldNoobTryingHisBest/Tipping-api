public class TournamentPredictionDto
{
    public int ParticipantId { get; set; }

    // ✅ alltid required
    public string MostCardsTeam { get; set; } = "";
    public int? TopScorerPlayerId { get; set; }

    // ✅ kun hvis tie oppstår
    public string? MostGoalsTeam { get; set; }
    public string? LeastGoalsTeam { get; set; }
    public string? MostConcededTeam { get; set; }
}