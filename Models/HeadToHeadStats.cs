public class HeadToHeadStats
{
    public int TeamId { get; set; }
    public int Points { get; set; }
    public int GoalsFor { get; set; }
    public int GoalsAgainst { get; set; }

    public int GoalDiff => GoalsFor - GoalsAgainst;
}
