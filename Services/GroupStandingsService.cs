using Dapper;
using Npgsql;
using System.Linq;

public class GroupStandingsService
{
    private readonly string _conn;

    public GroupStandingsService(IConfiguration config)
    {
        _conn = config.GetConnectionString("DefaultConnection");
    }

    // ✅ robust sammenligning av lag
    private bool IsSameTeam(string a, string b)
    {
        return a?.Trim().ToLower() == b?.Trim().ToLower();
    }

    public async Task<List<GroupTableDto>> GetStandings(string groupName)
    {
        using var conn = new NpgsqlConnection(_conn);

        var sql = @"
            SELECT 
                th.name AS Home,
                ta.name AS Away,
                m.homescore AS HomeScore,
                m.awayscore AS AwayScore,
                m.status AS Status,
                m.matchdate AS MatchDate
            FROM Match m
            JOIN Team th ON th.id = m.hometeamid
            JOIN Team ta ON ta.id = m.awayteamid
            WHERE UPPER(TRIM(m.groupname)) = UPPER(TRIM(@groupName));
        ";

        var matches = (await conn.QueryAsync<MatchDto>(sql, new { groupName })).ToList();

        // ✅ Kun ferdige matcher
        var finishedMatches = matches
            .Where(m => m.Status == "FINISHED")
            .ToList();

        // ✅ Finn alle lag
        var teams = matches
            .SelectMany(m => new[] { m.Home, m.Away })
            .Distinct()
            .ToList();

        var table = teams.Select(teamName =>
        {
            var teamMatches = finishedMatches
                .Where(m => IsSameTeam(m.Home, teamName) || IsSameTeam(m.Away, teamName))
                .ToList();

            int gf = 0, ga = 0, points = 0;
            int wins = 0, draws = 0, losses = 0;

            foreach (var m in teamMatches)
            {
                bool isHome = IsSameTeam(m.Home, teamName);

                int goalsFor = isHome ? m.HomeScore : m.AwayScore;
                int goalsAgainst = isHome ? m.AwayScore : m.HomeScore;

                gf += goalsFor;
                ga += goalsAgainst;

                // ✅ REN og riktig logikk
                if (m.HomeScore == m.AwayScore)
                {
                    draws++;
                    points += 1;
                }
                else if (
                    (isHome && m.HomeScore > m.AwayScore) ||
                    (!isHome && m.AwayScore > m.HomeScore)
                )
                {
                    wins++;
                    points += 3;
                }
                else
                {
                    losses++;
                }

            }

            return new GroupTableDto
            {
                Name = teamName,
                GoalsFor = gf,
                GoalsAgainst = ga,
                Points = points,
                Played = teamMatches.Count,
                Wins = wins,
                Draws = draws,
                Losses = losses
            };
        }).ToList();
        var sorted = table
            .OrderByDescending(t => t.Points)
            .ThenByDescending(t => GetHeadToHeadPoints(t, table, finishedMatches))
            .ThenByDescending(t => t.GoalDiff)
            .ThenByDescending(t => t.GoalsFor)
            .ToList();

        return sorted;
    }

    public List<GroupTableDto> GetStandingsFromPredictions(
        List<dynamic> matches,
        List<dynamic> predictions,
        int participantId)
    {
        var teams = matches
            .SelectMany(m => new[] { (string)m.home, (string)m.away })
            .Distinct()
            .ToList();

        var table = teams.Select(teamName =>
        {
            var teamMatches = matches
                .Where(m => 
                    ((string)m.home == teamName || (string)m.away == teamName))
                .ToList();

            int gf = 0, ga = 0, points = 0;

            foreach (var m in teamMatches)
            {
                var pr = predictions.FirstOrDefault(p =>
                    (int)p.matchid == (int)m.id &&
                    (int)p.participantid == participantId
                );

                if (pr == null) continue;

                bool isHome = (string)m.home == teamName;

                int hg = pr.predictedhomescore;
                int ag = pr.predictedawayscore;

                int gfor = isHome ? hg : ag;
                int gagainst = isHome ? ag : hg;

                gf += gfor;
                ga += gagainst;

                if (gfor > gagainst) points += 3;
                else if (gfor == gagainst) points += 1;
            }

            return new GroupTableDto
            {
                Name = teamName,
                GoalsFor = gf,
                GoalsAgainst = ga,
                Points = points
            };
        }).ToList();

        var fifaRanks = GetFifaRanksFromDb();

        // ✅ BRUK SAMME H2H + SORTERING SOM REAL
        var sorted = table
            .OrderByDescending(t => t.Points)
            .ThenByDescending(t => GetHeadToHeadPoints(t, table, matches))
            .ThenByDescending(t => t.GoalDiff)
            .ThenByDescending(t => t.GoalsFor)
            .ThenByDescending(t => fifaRanks.ContainsKey(t.Name) ? fifaRanks[t.Name] : 0)
            .ToList();

        return sorted;
    }
    private Dictionary<string, int> GetFifaRanksFromDb()
    {
        using var conn = new NpgsqlConnection(_conn);

        var teams = conn.Query(@"
            SELECT name, fifarank
            FROM team
        ");

        return teams.ToDictionary(
            t => (string)t.name,
            t => (int)t.fifarank,
            StringComparer.OrdinalIgnoreCase
        );
    }

    private int GetHeadToHeadPoints(
        GroupTableDto team,
        List<GroupTableDto> allTeams,
        List<MatchDto> matches)
    {
        var tiedTeams = allTeams
            .Where(t => t.Points == team.Points)
            .ToList();

        if (tiedTeams.Count <= 1)
            return 0;

        int points = 0;

        foreach (var opponent in tiedTeams)
        {
            if (opponent.Name == team.Name)
                continue;

            var match = matches.FirstOrDefault(m =>
                (IsSameTeam(m.Home, team.Name) && IsSameTeam(m.Away, opponent.Name)) ||
                (IsSameTeam(m.Home, opponent.Name) && IsSameTeam(m.Away, team.Name))
            );

            if (match == null)
                continue;

            int hg = match.HomeScore;
            int ag = match.AwayScore;

            bool isHome = IsSameTeam(match.Home, team.Name);

            int gf = isHome ? hg : ag;
            int ga = isHome ? ag : hg;

            if (gf > ga) points += 3;
            else if (gf == ga) points += 1;
        }

        return points;
    }
    private int GetHeadToHeadPoints(
        GroupTableDto team,
        List<GroupTableDto> allTeams,
        List<dynamic> matches)
    {
        var tiedTeams = allTeams
            .Where(t => t.Points == team.Points)
            .ToList();

        if (tiedTeams.Count <= 1)
            return 0;

        int points = 0;

        foreach (var opponent in tiedTeams)
        {
            if (opponent.Name == team.Name)
                continue;

            var match = matches.FirstOrDefault(m =>
                ((string)m.home == team.Name && (string)m.away == opponent.Name) ||
                ((string)m.home == opponent.Name && (string)m.away == team.Name)
            );

            if (match == null)
                continue;

            int hg = match.homescore ?? 0;
            int ag = match.awayscore ?? 0;

            bool isHome = (string)match.home == team.Name;

            int gf = isHome ? hg : ag;
            int ga = isHome ? ag : hg;

            if (gf > ga) points += 3;
            else if (gf == ga) points += 1;
        }

        return points;
    }
}