public class TournamentPredictionResponseDto
{
    public int ParticipantId { get; set; }

    public string MostCardsTeam { get; set; } = "";
    public int? TopScorerPlayerId { get; set; }

    public string? MostGoalsTeam { get; set; }
    public string? LeastGoalsTeam { get; set; }
    public string? MostConcededTeam { get; set; }
}