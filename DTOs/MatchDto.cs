public class MatchDto
{
    public string Home { get; set; } = "";
    public string Away { get; set; } = "";

    public int HomeScore { get; set; }
    public int AwayScore { get; set; }

    public string Status { get; set; } = "";

    public DateTime MatchDate { get; set; }
}
