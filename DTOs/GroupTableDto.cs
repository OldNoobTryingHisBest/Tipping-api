public class GroupTableDto
{
    public int TeamId { get; set; }
    public string Name { get; set; } = "";
    public string GroupName { get; set; } = "";

    public int Played { get; set; }
    public int Points { get; set; }
    public int Wins { get; set; }
    public int Draws { get; set; }
    public int Losses { get; set; }
    public int GoalsFor { get; set; }
    public int GoalsAgainst { get; set; }
    public int GoalDiff => GoalsFor - GoalsAgainst;

    public int FifaRank { get; set; }
}
