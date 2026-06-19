public class TeamStatResult
{
    // ✅ NYE (lists)
    public List<string> MostGoalsTeams { get; set; } = new();
    public List<string> LeastGoalsTeams { get; set; } = new();
    public List<string> MostConcededTeams { get; set; } = new();

    // ✅ behold disse
    public int MostGoals { get; set; }
    public int LeastGoals { get; set; }
    public int MostConceded { get; set; }

    // ✅ behold gamle for kompatibilitet (VIKTIG!)
    public string? MostGoalsTeam { get; set; }
    public string? LeastGoalsTeam { get; set; }
    public string? MostConcededTeam { get; set; }
}
