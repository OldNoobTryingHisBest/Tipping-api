using Npgsql;
using Dapper;
using TippingApp.Api.Models;
namespace TippingApp.Api.Services;

public class ScoringService
{
    private readonly GroupStandingsService _groupStandingsService;

    public ScoringService(GroupStandingsService groupStandingsService)
    {
        _groupStandingsService = groupStandingsService;
    }

    public int CalculateMatchPoints(dynamic prediction, dynamic match)
    {
        if ((string)match.status != "FINISHED") return 0;

        int ph = (int)prediction.predictedhomescore;
        int pa = (int)prediction.predictedawayscore;

        int ah = match.homescore == null ? 0 : (int)match.homescore;
        int aa = match.awayscore == null ? 0 : (int)match.awayscore;

        if (ph == ah && pa == aa)
            return 3;

        var pd = ph - pa;
        var ad = ah - aa;

        if ((pd > 0 && ad > 0) ||
            (pd < 0 && ad < 0) ||
            (pd == 0 && ad == 0))
            return 1;

        return 0;
    }


    public async Task<int> CalculateTablePoints(
        List<dynamic> matches,
        List<dynamic> predictions,
        Dictionary<string, List<(string Team, int Rank)>> realTables,
        int participantId,
        string participantName
    )
    {

        int totalPoints = 0;

        var groups = realTables.Keys
            .Select(g => g.Trim().ToUpper())
            .ToList();

        foreach (var group in groups)
        {
            var groupMatches = matches
                .Where(m =>
                    m.groupname != null &&
                    ((string)m.groupname).Trim().ToUpper() == group
                )
                .ToList();

            // ✅ ✅ NY FIX (HER!)
            bool isGroupFinished = groupMatches.Any() &&
                groupMatches.All(m => (string)m.status == "FINISHED");

            if (!isGroupFinished)
            {
                continue; // ❗ hopp over denne gruppa helt
            }

            var predictedTable = _groupStandingsService.GetStandingsFromPredictions(
                groupMatches,
                predictions,
                participantId
            );


            // ✅ REAL TABLE
            var realTable = realTables[group]
                .OrderBy(x => x.Rank)
                .Select(x => x.Team.Trim())
                .ToList();

            // ✅ COMPARE
            int groupPoints = 0;

            for (int i = 0; i < realTable.Count; i++)
            {
                var predicted = predictedTable.ElementAtOrDefault(i)?.Name?.ToLower();
                var actual = realTable.ElementAtOrDefault(i)?.ToLower();

                if (predicted == actual)
                {
                    groupPoints += 3;
                }
            }

            totalPoints += groupPoints;
        }

        return totalPoints;
    }

    //private class TeamRow
    //{
    //    public string Name { get; set; } = "";
    //    public int Points { get; set; }
    //    public int GoalDiff { get; set; }
    //    public int GoalsFor { get; set; }
    //}

    public class KnockoutStagePoints
    {
        public int Correct { get; set; }
        public int Total { get; set; }
        public int Points { get; set; }
        public List<dynamic> Teams { get; set; }
    }

    public int CalculateKnockoutMatchPoints(
        dynamic prediction,
        dynamic actualMatch,
        string? predictedHome,
        string? predictedAway,
        string? actualHome,
        string? actualAway)
    {


        // ✅ ikke ferdig kamp → 0 poeng
        if (actualMatch == null || (string?)actualMatch.status != "FINISHED")
            return 0;

        // ✅ ingen prediction → 0 poeng
        if (prediction == null)
            return 0;

        // ✅ hent score (90 min)
        int? ph90 = (int?)prediction.predictedhomescore;
        int? pa90 = (int?)prediction.predictedawayscore;

        int? ah90 = (int?)actualMatch.homescore_90;
        int? aa90 = (int?)actualMatch.awayscore_90;

        // ✅ manglende data → 0 poeng
        if (ph90 == null || pa90 == null || ah90 == null || aa90 == null)
            return 0;

        // ✅ riktig 90-min resultat?
        bool correctResult90 = (ph90 == ah90 && pa90 == aa90);

        if (!correctResult90)
            return 0;

        // ✅ trygg string-sammenligning
        bool hasActualTeams =
            !string.IsNullOrWhiteSpace(actualHome) &&
            !string.IsNullOrWhiteSpace(actualAway);

        bool hasPredictedTeams =
            !string.IsNullOrWhiteSpace(predictedHome) &&
            !string.IsNullOrWhiteSpace(predictedAway);

        bool correctTeams = false;

        if (hasActualTeams && hasPredictedTeams)
        {
            correctTeams =
                predictedHome.Trim().Equals(actualHome.Trim(), StringComparison.OrdinalIgnoreCase) &&
                predictedAway.Trim().Equals(actualAway.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        // ✅ scoring-regel
        return correctTeams ? 5 : 2;
    }
    public int CalculateKnockoutProgressionPoints(
        List<string> predictedTeams,
        List<string> actualTeams,
        int pointsPerTeam)
    {
        if (predictedTeams == null || actualTeams == null)
            return 0;

        int points = 0;

        // ✅ fjern null + duplikater
        var uniquePredicted = predictedTeams
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase);

        // ✅ gjør lookup rask og robust
        var actualSet = new HashSet<string>(
            actualTeams
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Select(t => t.Trim()),
            StringComparer.OrdinalIgnoreCase
        );

        foreach (var team in uniquePredicted)
        {
            if (actualSet.Contains(team))
            {
                points += pointsPerTeam;
            }
        }

        return points;
    }
    public async Task<Dictionary<string, KnockoutStagePoints>> CalculateKnockoutStagePoints(
        NpgsqlConnection conn,
        int participantId,
        SeedResolverService resolver)
    {
        var seedMap = await resolver.BuildSeedMapForUser(conn, participantId);

        var matches = (await conn.QueryAsync(@"
            SELECT 
                m.id,
                m.stage,
                m.status,
                m.homeseed,
                m.awayseed,
                t1.name AS home,
                t2.name AS away,
                m.homescore,
                m.awayscore
            FROM match m
            LEFT JOIN team t1 ON t1.id = m.hometeamid
            LEFT JOIN team t2 ON t2.id = m.awayteamid
            WHERE m.stage != 'GROUP'
        ")).ToList();

        var predictions = (await conn.QueryAsync(@"
            SELECT matchid, predictedhomescore, predictedawayscore
            FROM matchprediction
            WHERE participantid = @participantId
        ", new { participantId })).ToList();

        var stageMultipliers = new Dictionary<string, int>
        {
            { "R32", 5 },
            { "R16", 10 },
            { "QF", 15 },
            { "SEMI", 20 },
            { "FINAL", 40 }
            // 3RD og WINNER håndteres separat ✅
        };

        var result = new Dictionary<string, KnockoutStagePoints>();

        foreach (var stage in stageMultipliers.Keys.Concat(new[] { "3RD" }))
        {
            var stageMatches = matches
                .Where(m => ((string)m.stage).Trim().Equals(stage, StringComparison.OrdinalIgnoreCase))
                .ToList();

            // ✅ Runden må være ferdig
            if (!stageMatches.Any() || stageMatches.Any(m => (string)m.status != "FINISHED"))
                continue;

            var actualWinners = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var predictedWinners = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var m in stageMatches)
            {
                // ✅ ACTUAL winner
                if (m.homescore != null && m.awayscore != null)
                {
                    string? home = m.home;
                    string? away = m.away;

                    // ✅ fallback til seedMap hvis lag ikke er satt i DB
                    if (string.IsNullOrWhiteSpace(home) &&
                        m.homeseed != null &&
                        seedMap.ContainsKey((string)m.homeseed))
                    {
                        home = seedMap[(string)m.homeseed];
                    }

                    if (string.IsNullOrWhiteSpace(away) &&
                        m.awayseed != null &&
                        seedMap.ContainsKey((string)m.awayseed))
                    {
                        away = seedMap[(string)m.awayseed];
                    }

                    if (!string.IsNullOrWhiteSpace(home) && !string.IsNullOrWhiteSpace(away))
                    {
                        string actualWinner = (int)m.homescore > (int)m.awayscore
                            ? home
                            : away;

                        actualWinners.Add(actualWinner);
                    }
                }

                // ✅ PREDICTED winner
                var pr = predictions.FirstOrDefault(p => (int)p.matchid == (int)m.id);

                if (pr != null &&
                    m.homeseed != null &&
                    m.awayseed != null &&
                    seedMap.ContainsKey((string)m.homeseed) &&
                    seedMap.ContainsKey((string)m.awayseed))
                {
                    var home = seedMap[(string)m.homeseed];
                    var away = seedMap[(string)m.awayseed];

                    string predictedWinner = (int)pr.predictedhomescore > (int)pr.predictedawayscore
                        ? home
                        : away;

                    predictedWinners.Add(predictedWinner);
                }
            }
            int correct = actualWinners.Count(t => predictedWinners.Contains(t));

            int points = 0;

            // ✅ STANDARD RUNDESCORE
            if (stageMultipliers.ContainsKey(stage))
            {
                int multiplier = stageMultipliers[stage];
                points += correct * multiplier;
            }

            // ✅ BRONSEFINALE (kun én kamp)
            if (stage == "3RD" && stageMatches.Count == 1)
            {
                var m = stageMatches.First();

                if (m.homescore != null && m.awayscore != null)
                {
                    string winner = (int)m.homescore > (int)m.awayscore
                        ? m.home
                        : m.away;

                    if (predictedWinners.Contains(winner))
                    {
                        points += 30;
                    }
                }
            }

            // ✅ FINAL WINNER BONUS
            if (stage == "FINAL" && stageMatches.Count == 1)
            {
                var m = stageMatches.First();

                if (m.homescore != null && m.awayscore != null)
                {
                    string winner = (int)m.homescore > (int)m.awayscore
                        ? m.home
                        : m.away;

                    if (predictedWinners.Contains(winner))
                    {
                        points += 60;
                    }
                }
            }

            var multiplierForDisplay = stageMultipliers.ContainsKey(stage)
                ? stageMultipliers[stage]
                : (stage == "3RD" ? 30 : 0);

            var teams = actualWinners.Select(t => (dynamic)new
            {
                team = t,
                correct = predictedWinners.Contains(t),
                points = predictedWinners.Contains(t) ? multiplierForDisplay : 0
            }).ToList();

            result[stage] = new KnockoutStagePoints
            {
                Correct = correct,
                Total = actualWinners.Count,
                Points = points,
                Teams = teams
            };
        }

        return result;
    }

    public async Task<(int matchPoints, int tablePoints, int knockoutPoints, int teamStatPoints, int totalPoints)>
        CalculateTotalForParticipant(
            NpgsqlConnection conn,
            int participantId,
            SeedResolverService resolver,
            Dictionary<string, List<(string Team, int Rank)>> realGrouped)
    {
        // ✅ hent ALT som trengs (samme som GetByParticipant)
        var data = (await conn.QueryAsync(@"
            SELECT 
                mp.matchid,
                t1.name AS home,
                t2.name AS away,
                mp.predictedhomescore,
                mp.predictedawayscore,
                m.homescore,
                m.awayscore,
                m.homescore_90,
                m.awayscore_90,
                m.stage,
                m.status,
                m.homeseed,
                m.awayseed,
                m.groupname
            FROM matchprediction mp
            LEFT JOIN match m ON m.id = mp.matchid
            LEFT JOIN team t1 ON t1.id = m.hometeamid
            LEFT JOIN team t2 ON t2.id = m.awayteamid
            WHERE mp.participantid = @participantId
        ", new { participantId })).ToList();

        var seedMap = await resolver.BuildSeedMapForUser(conn, participantId);

        int matchPoints = 0;

        // ✅ MATCH + KO MATCH POINTS (identisk med MyTips)
        foreach (var d in data)
        {
            string stage = (string?)d.stage ?? "GROUP";

            int pts = 0;

            if (stage == "GROUP")
            {
                pts = CalculateMatchPoints(d, d);
            }
            else
            {
                string? predictedHome = null;
                string? predictedAway = null;

                if (d.homeseed != null && seedMap.ContainsKey((string)d.homeseed))
                    predictedHome = seedMap[(string)d.homeseed];

                if (d.awayseed != null && seedMap.ContainsKey((string)d.awayseed))
                    predictedAway = seedMap[(string)d.awayseed];

                string? actualHome = d.home;
                string? actualAway = d.away;

                if (string.IsNullOrWhiteSpace(actualHome) &&
                    d.homeseed != null &&
                    seedMap.ContainsKey((string)d.homeseed))
                {
                    actualHome = seedMap[(string)d.homeseed];
                }

                if (string.IsNullOrWhiteSpace(actualAway) &&
                    d.awayseed != null &&
                    seedMap.ContainsKey((string)d.awayseed))
                {
                    actualAway = seedMap[(string)d.awayseed];
                }

                pts = CalculateKnockoutMatchPoints(
                    d,
                    d,
                    predictedHome,
                    predictedAway,
                    actualHome,
                    actualAway
                );
            }

            matchPoints += pts;
        }

        // ✅ TABLE POINTS
        var matches = (await conn.QueryAsync(@"
            SELECT 
                m.id,
                t1.name AS home,
                t2.name AS away,
                m.groupname,
                m.status,
                m.homescore,
                m.awayscore,
                m.stage,
                m.homeseed,
                m.awayseed
            FROM match m
            LEFT JOIN team t1 ON t1.id = m.hometeamid
            LEFT JOIN team t2 ON t2.id = m.awayteamid
        ")).ToList<dynamic>();

        var predictions = data.Select(d => new
        {
            participantid = participantId,
            matchid = d.matchid,
            predictedhomescore = d.predictedhomescore,
            predictedawayscore = d.predictedawayscore
        }).ToList<dynamic>();

        int tablePoints = await CalculateTablePoints(
            matches,
            predictions,
            realGrouped,
            participantId,
            ""
        );

        // ✅ KNOCKOUT BONUS
        var knockout = await CalculateKnockoutStagePoints(conn, participantId, resolver);
        int knockoutPoints = knockout.Values.Sum(x => x.Points);

        var userStats = CalculateTeamStatsFromPredictions(matches, predictions, participantId);
        var actualStats = CalculateActualTeamStats(matches);

        int teamStatPoints = CalculateTeamStatPoints(userStats, actualStats);

        int totalPoints = matchPoints + tablePoints + knockoutPoints + teamStatPoints;

        return (matchPoints, tablePoints, knockoutPoints, teamStatPoints, totalPoints);
    }
    public async Task<int> CalculateTablePointsForGroup(
        List<dynamic> matches,
        List<dynamic> predictions,
        string group,
        List<string> realTable,
        int participantId)
    {
        var groupMatches = matches
            .Where(m =>
                m.groupname != null &&
                ((string)m.groupname).Trim().ToUpper() == group.Trim().ToUpper()
            )
            .ToList();

        var predictedTable = _groupStandingsService.GetStandingsFromPredictions(
            groupMatches,
            predictions,
            participantId
        );

        int points = 0;

        for (int i = 0; i < realTable.Count; i++)
        {
            var predicted = predictedTable.ElementAtOrDefault(i)?.Name;
            var actual = realTable.ElementAtOrDefault(i);

            if (string.Equals(predicted, actual, StringComparison.OrdinalIgnoreCase))
            {
                points += 3;
            }
        }

        return points;
    }
    public TeamStatResult CalculateActualTeamStats(List<dynamic> matches)
    {
        var stats = new Dictionary<string, (int gf, int ga)>();

        foreach (var m in matches.Where(m => (string)m.status == "FINISHED"))
        {
            string? home = m.home;
            string? away = m.away;

            // ✅ FIX: skip hvis null
            if (string.IsNullOrWhiteSpace(home) || string.IsNullOrWhiteSpace(away))
                continue;

            int hg = (int)m.homescore;
            int ag = (int)m.awayscore;

            if (!stats.ContainsKey(home)) stats[home] = (0, 0);
            if (!stats.ContainsKey(away)) stats[away] = (0, 0);

            stats[home] = (stats[home].gf + hg, stats[home].ga + ag);
            stats[away] = (stats[away].gf + ag, stats[away].ga + hg);
        }

        if (!stats.Any())
            return new TeamStatResult();

        var maxGoals = stats.Max(t => t.Value.gf);
        var minGoals = stats.Min(t => t.Value.gf);
        var maxConceded = stats.Max(t => t.Value.ga);

        var mostGoalsTeams = stats
            .Where(t => t.Value.gf == maxGoals)
            .Select(t => t.Key)
            .ToList();

        var leastGoalsTeams = stats
            .Where(t => t.Value.gf == minGoals)
            .Select(t => t.Key)
            .ToList();

        var mostConcededTeams = stats
            .Where(t => t.Value.ga == maxConceded)
            .Select(t => t.Key)
            .ToList();

        return new TeamStatResult
        {
            MostGoalsTeams = mostGoalsTeams,
            LeastGoalsTeams = leastGoalsTeams,
            MostConcededTeams = mostConcededTeams,

            MostGoals = maxGoals,
            LeastGoals = minGoals,
            MostConceded = maxConceded
        };
    }

    public TeamStatResult CalculateTeamStatsFromPredictions(
        List<dynamic> matches,
        List<dynamic> predictions,
        int participantId,
        Dictionary<string, string>? seedMap = null // ✅ NY
    )
    {
        var stats = new Dictionary<string, (int gf, int ga)>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var match in matches)
        {
            int matchId = match.id != null ? (int)match.id : 0;

            var prediction = predictions.FirstOrDefault(p =>
                (int)p.matchid == matchId &&
                (int)p.participantid == participantId
            );

            if (prediction == null)
                continue;

            int? hg = prediction.predictedhomescore;
            int? ag = prediction.predictedawayscore;

            if (hg == null || ag == null)
                continue;

            string? home = match.home;
            string? away = match.away;

            string? stage = match.stage;

            // ✅ 🔥 FIX: resolve knockout teams via seedMap
            if (stage != null && stage != "GROUP" && seedMap != null)
            {
                if (string.IsNullOrWhiteSpace(home) &&
                    match.homeseed != null &&
                    seedMap.ContainsKey((string)match.homeseed))
                {
                    home = seedMap[(string)match.homeseed];
                }

                if (string.IsNullOrWhiteSpace(away) &&
                    match.awayseed != null &&
                    seedMap.ContainsKey((string)match.awayseed))
                {
                    away = seedMap[(string)match.awayseed];
                }
            }

            // ✅ fortsatt null? skip
            if (string.IsNullOrWhiteSpace(home) || string.IsNullOrWhiteSpace(away))
                continue;

            // ✅ init
            if (!stats.ContainsKey(home))
                stats[home] = (0, 0);

            if (!stats.ContainsKey(away))
                stats[away] = (0, 0);

            // ✅ goals for / against
            stats[home] = (
                stats[home].gf + hg.Value,
                stats[home].ga + ag.Value
            );

            stats[away] = (
                stats[away].gf + ag.Value,
                stats[away].ga + hg.Value
            );
        }

        if (!stats.Any())
            return new TeamStatResult();

        var maxGoals = stats.Max(t => t.Value.gf);
        var minGoals = stats.Min(t => t.Value.gf);
        var maxConceded = stats.Max(t => t.Value.ga);

        var mostGoalsTeams = stats
            .Where(t => t.Value.gf == maxGoals)
            .Select(t => t.Key)
            .ToList();

        var leastGoalsTeams = stats
            .Where(t => t.Value.gf == minGoals)
            .Select(t => t.Key)
            .ToList();

        var mostConcededTeams = stats
            .Where(t => t.Value.ga == maxConceded)
            .Select(t => t.Key)
            .ToList();

        return new TeamStatResult
        {
            // ✅ LISTS (DET VI MANGLER!)
            MostGoalsTeams = mostGoalsTeams,
            LeastGoalsTeams = leastGoalsTeams,
            MostConcededTeams = mostConcededTeams,

            // ✅ SINGLE (for scoring og fallback)
            MostGoalsTeam = mostGoalsTeams.FirstOrDefault(),
            LeastGoalsTeam = leastGoalsTeams.FirstOrDefault(),
            MostConcededTeam = mostConcededTeams.FirstOrDefault(),

            MostGoals = maxGoals,
            LeastGoals = minGoals,
            MostConceded = maxConceded
        };

    }
    public int CalculateTeamStatPoints(
        TeamStatResult userStats,
        TeamStatResult actualStats)
    {
        int points = 0;

        if (!string.IsNullOrWhiteSpace(actualStats.MostGoalsTeam) &&
            userStats.MostGoalsTeam == actualStats.MostGoalsTeam)
            points += 10;

        if (!string.IsNullOrWhiteSpace(actualStats.LeastGoalsTeam) &&
            userStats.LeastGoalsTeam == actualStats.LeastGoalsTeam)
            points += 10;

        if (!string.IsNullOrWhiteSpace(actualStats.MostConcededTeam) &&
            userStats.MostConcededTeam == actualStats.MostConcededTeam)
            points += 10;

        return points;
    }
    public string CalculateMostCardsTeam(List<dynamic> events)
    {
        if (events == null || !events.Any())
            return string.Empty;

        var stats = new Dictionary<string, (int yellow, int red)>(StringComparer.OrdinalIgnoreCase);

        foreach (var e in events)
        {
            // ✅ Safeguards
            if (e == null)
                continue;

            string team = e.team?.ToString()?.Trim() ?? "";
            string type = e.type?.ToString()?.Trim().ToUpper() ?? "";

            if (string.IsNullOrWhiteSpace(team) || string.IsNullOrWhiteSpace(type))
                continue;

            // ✅ Init
            if (!stats.ContainsKey(team))
                stats[team] = (0, 0);

            var current = stats[team];

            // ✅ Robust type handling
            switch (type)
            {
                case "YELLOW":
                case "YELLOW_CARD":
                    stats[team] = (current.yellow + 1, current.red);
                    break;

                case "RED":
                case "RED_CARD":
                    stats[team] = (current.yellow, current.red + 1);
                    break;

                default:
                    // ✅ unknown type → ignore (future-proof)
                    break;
            }
        }

        if (!stats.Any())
            return string.Empty;

        // ✅ Sorting logic (centralized)
        var winner = stats
            .Select(t => new
            {
                Team = t.Key,
                Yellow = t.Value.yellow,
                Red = t.Value.red,
                Score = t.Value.yellow + (t.Value.red * 2)
            })
            .OrderByDescending(x => x.Score)
            .ThenByDescending(x => x.Red)
            .First();

        return winner.Team;
    }


    public int? CalculateTopScorerPlayerId(List<dynamic> events)
    {
        if (events == null || events.Count == 0)
            return null;

        var stats = new Dictionary<int, int>();

        foreach (var e in events)
        {
            if (e == null)
                continue;

            string type = e.type?.ToString()?.Trim().ToUpper() ?? "";

            // ✅ Støtt flere typer mål
            bool isGoal =
                type == "GOAL" ||
                type == "SCORE" ||
                type == "PENALTY_GOAL";

            // ❌ ekskluder selvmål
             if (!isGoal || type == "OWN_GOAL")
                continue;

            if (e.player_id == null)
                continue;

            int playerId = (int)e.player_id;

            if (!stats.ContainsKey(playerId))
                stats[playerId] = 0;

            stats[playerId]++;
        }

        if (stats.Count == 0)
            return null;

        // ✅ deterministisk sortering:
        // 1. flest mål
        // 2. lavest playerId (stable tie-break)
        var topPlayer = stats
            .OrderByDescending(x => x.Value)
            .ThenBy(x => x.Key)
            .First();

        return topPlayer.Key;
    }
    // Turneringspoeng!
    public async Task<int> CalculateTournamentPoints(
        NpgsqlConnection conn,
        int participantId,
        SeedResolverService resolver
    )
    {
        
        // ✅ hent matches
        var matches = (await conn.QueryAsync(@"
            SELECT 
                m.id,
                t1.name AS home,
                t2.name AS away,
                m.groupname,
                m.stage,
                m.homeseed,
                m.awayseed,
                m.status,
                m.homescore,
                m.awayscore
            FROM match m
            LEFT JOIN team t1 ON t1.id = m.hometeamid
            LEFT JOIN team t2 ON t2.id = m.awayteamid
        ")).ToList<dynamic>();

        var isFinalFinished = matches.Any(m =>
            m.stage == "FINAL" &&
            m.status == "FINISHED"
        );

        if (!isFinalFinished)
        {
            return 0;
        }

        // ✅ hent predictions
        var predictions = (await conn.QueryAsync(@"
            SELECT *
            FROM matchprediction
            WHERE participantid = @participantId
        ", new { participantId })).ToList<dynamic>();

        // ✅ seed map
        var seedMap = await resolver.BuildSeedMapForUser(conn, participantId);

        // ✅ beregn stats (dette var “magien din”)
        var stats = CalculateTeamStatsFromPredictions(
            matches,
            predictions,
            participantId,
            seedMap
        );

        // ✅ hent faktiske (actual) stats fra kamper
        var finishedMatches = matches
            .Where(m => m.status == "FINISHED" && m.home != null && m.away != null)
            .ToList();

        var actualMatches = matches
            .Where(m =>
                m.status == "FINISHED" &&
                m.home != null &&
                m.away != null &&
                m.homescore != null &&
                m.awayscore != null
            )
            .ToList();

        var actualStats = CalculateActualTeamStats(actualMatches);

        // Kort-innhenting
        var cardEvents = await conn.QueryAsync(@"
            SELECT 
                t.name AS team,
                e.type
            FROM match_events e
            JOIN players p ON p.id = e.player_id
            JOIN team t ON t.id = p.team_id
            JOIN match m ON m.id = e.match_id
            WHERE m.status = 'FINISHED'
        ");

        var cardGrouped = cardEvents
        .GroupBy(e => (string)e.team)
        .Select(g => new
        {
            Team = g.Key,
            Yellow = g.Count(e => string.Equals(e.type?.ToString(), "YELLOW", StringComparison.OrdinalIgnoreCase)),
            Red = g.Count(e => string.Equals(e.type?.ToString(), "RED", StringComparison.OrdinalIgnoreCase)),
            Score = g.Count(e => string.Equals(e.type?.ToString(), "YELLOW", StringComparison.OrdinalIgnoreCase)) +
            g.Count(e => string.Equals(e.type?.ToString(), "RED", StringComparison.OrdinalIgnoreCase)) * 2
        })
        .ToList();

        var mostCardsTeams = cardGrouped.Any()
            ? cardGrouped
                .Where(t => t.Score == cardGrouped.Max(x => x.Score))
                .Select(t => t.Team)
                .ToList()
            : new List<string>();


        // ✅ hent manual
        var manual = await conn.QueryFirstOrDefaultAsync(@"
            SELECT
                most_goals_team,
                least_goals_team,
                most_conceded_team,
                most_cards_team,
                top_scorer_player_id
            FROM tournament_prediction
            WHERE participantid = @participantId
        ", new { participantId });

        if (manual == null) return 0;

        int points = 0;

        // ✅ MOST GOALS
        var mostGoals =
            !string.IsNullOrWhiteSpace((string?)manual.most_goals_team)
                ? manual.most_goals_team
                : stats?.MostGoalsTeams?.FirstOrDefault(); // ✅ fallback

        if (!string.IsNullOrWhiteSpace(mostGoals) &&
            actualStats?.MostGoalsTeams?.Contains(mostGoals) == true)
        {
            points += 10;
        }

        // ✅ LEAST GOALS
        var leastGoals =
            !string.IsNullOrWhiteSpace((string?)manual.least_goals_team)
                ? manual.least_goals_team
                : stats?.LeastGoalsTeams?.FirstOrDefault();

        if (!string.IsNullOrWhiteSpace(leastGoals) &&
            actualStats?.LeastGoalsTeams?.Contains(leastGoals) == true)
        {
            points += 10;
        }
        // ✅ CONCEDED
        var conceded =
            !string.IsNullOrWhiteSpace((string?)manual.most_conceded_team)
                ? manual.most_conceded_team
                : stats?.MostConcededTeams?.FirstOrDefault();

        if (!string.IsNullOrWhiteSpace(conceded) &&
            actualStats?.MostConcededTeams?.Contains(conceded) == true)
        {
            points += 10;
        }

        // ✅ CARDS (hvis du vil ta med senere)
        var mostCards = (string?)manual.most_cards_team;

        if (!string.IsNullOrWhiteSpace(mostCards) &&
            mostCardsTeams.Contains(mostCards))
        {
            points += 10;
        }

        // ✅ TOP SCORER
        var actualTopScorerId = await conn.ExecuteScalarAsync<int?>(@"
            SELECT player_id
            FROM match_events
            WHERE type IN ('GOAL', 'SCORE', 'PENALTY_GOAL')
            GROUP BY player_id
            ORDER BY COUNT(*) DESC
            LIMIT 1
        ");

        if (manual.top_scorer_player_id == actualTopScorerId)
            points += 25;

        return points;
    }
    public async Task<object> CalculateTournamentBreakdown(
        NpgsqlConnection conn,
        int participantId,
        SeedResolverService resolver)
    {
        // ✅ hent total (du har denne)
        var totalPoints = await CalculateTournamentPoints(conn, participantId, resolver);

        // ✅ HENT SAMME DATA SOM I CalculateTournamentPoints
        var manual = await conn.QueryFirstOrDefaultAsync(@"
            SELECT
                most_goals_team,
                least_goals_team,
                most_conceded_team,
                most_cards_team,
                top_scorer_player_id
            FROM tournament_prediction
            WHERE participantid = @participantId
        ", new { participantId });

        var matches = (await conn.QueryAsync(@"
            SELECT 
                m.id,
                t1.name AS home,
                t2.name AS away,
                m.groupname,
                m.stage,
                m.status,
                m.homescore,
                m.awayscore
            FROM match m
            LEFT JOIN team t1 ON t1.id = m.hometeamid
            LEFT JOIN team t2 ON t2.id = m.awayteamid
        ")).ToList<dynamic>();

        var actualMatches = matches
            .Where(m => m.status == "FINISHED"
                && m.home != null
                && m.away != null
                && m.homescore != null
                && m.awayscore != null)
            .ToList();

        
        var isFinalFinished = matches.Any(m =>
            m.stage == "FINAL" &&
            m.status == "FINISHED"
        );


        var actualStats = CalculateActualTeamStats(actualMatches);

        // ✅ CARDS (samme som tidligere)
        var cardEvents = await conn.QueryAsync(@"
            SELECT 
                t.name AS team,
                e.type
            FROM match_events e
            JOIN players p ON p.id = e.player_id
            JOIN team t ON t.id = p.team_id
            JOIN match m ON m.id = e.match_id
            WHERE m.status = 'FINISHED'
        ");

        var cardGrouped = cardEvents
            .GroupBy(e => (string)e.team)
            .Select(g => new
            {
                Team = g.Key,
                Score =
                    g.Count(e => ((string)e.type).ToUpper() == "YELLOW") +
                    g.Count(e => ((string)e.type).ToUpper() == "RED") * 2
            })
            .ToList();

        var mostCardsTeams = cardGrouped.Any()
            ? cardGrouped.Where(t => t.Score == cardGrouped.Max(x => x.Score))
                .Select(t => t.Team)
                .ToList()
            : new List<string>();


        var actualTopScorerId = await conn.ExecuteScalarAsync<int?>(@"
            SELECT player_id
            FROM match_events
            WHERE type IN ('GOAL','SCORE','PENALTY_GOAL')
            GROUP BY player_id
            ORDER BY COUNT(*) DESC
            LIMIT 1
        ");

        var actualTopScorerName = await conn.ExecuteScalarAsync<string>(@"
            SELECT p.name
            FROM match_events e
            JOIN players p ON p.id = e.player_id
            WHERE e.type IN ('GOAL','SCORE','PENALTY_GOAL')
            GROUP BY p.name
            ORDER BY COUNT(*) DESC
            LIMIT 1
        ");

        // ✅ SAFETY
        if (manual == null)
        {
            return new
            {
                isFinalFinished, // ✅ NY
                mostGoals = new { correct = false, points = 0 },
                leastGoals = new { correct = false, points = 0 },
                mostConceded = new { correct = false, points = 0 },
                mostCards = new { correct = false, points = 0 },
                topScorer = new { correct = false, points = 0 },
                total = 0
            };
        }

        // ✅ CALCULATIONS
    
        var predictions = (await conn.QueryAsync(@"
            SELECT * FROM matchprediction WHERE participantid = @participantId
        ", new { participantId })).ToList<dynamic>();

        var userStats = CalculateTeamStatsFromPredictions(matches, predictions, participantId);

        var mostGoals =
            !string.IsNullOrWhiteSpace((string?)manual.most_goals_team)
                ? (string)manual.most_goals_team
                : userStats?.MostGoalsTeams?.FirstOrDefault();
        
        var mostGoalsCorrect =
            !string.IsNullOrWhiteSpace(mostGoals) &&
            actualStats?.MostGoalsTeams?.Contains(mostGoals) == true;

        var leastGoals =
            !string.IsNullOrWhiteSpace((string?)manual.least_goals_team)
                ? (string)manual.least_goals_team
                : userStats?.LeastGoalsTeams?.FirstOrDefault(); 

        var leastGoalsCorrect =
            !string.IsNullOrWhiteSpace(leastGoals) &&
            actualStats?.LeastGoalsTeams?.Contains(leastGoals) == true;

        var conceded =
            !string.IsNullOrWhiteSpace((string?)manual.most_conceded_team)
                ? (string)manual.most_conceded_team
                : userStats?.MostConcededTeams?.FirstOrDefault();
    
        var concededCorrect =
            !string.IsNullOrWhiteSpace(conceded) &&
            actualStats?.MostConcededTeams?.Contains(conceded) == true;

        var cardsCorrect =
            !string.IsNullOrWhiteSpace((string?)manual.most_cards_team) &&
            mostCardsTeams.Contains((string)manual.most_cards_team);

        var topScorerCorrect =
            manual.top_scorer_player_id != null &&
            manual.top_scorer_player_id == actualTopScorerId;


        // ✅ RETURN
        return new
        {
            isFinalFinished, // ✅ NY
            mostGoals = new { correct = mostGoalsCorrect, points = mostGoalsCorrect ? 10 : 0, actual = actualStats?.MostGoalsTeams, user = mostGoals},
            leastGoals = new { correct = leastGoalsCorrect, points = leastGoalsCorrect ? 10 : 0, actual = actualStats?.LeastGoalsTeams, user = leastGoals},
            mostConceded = new { correct = concededCorrect, points = concededCorrect ? 10 : 0, actual = actualStats?.MostConcededTeams, user = conceded},
            mostCards = new { correct = cardsCorrect, points = cardsCorrect ? 10 : 0, actual = mostCardsTeams, user = manual.most_cards_team},
            topScorer = new { correct = topScorerCorrect, points = topScorerCorrect ? 25 : 0, actual = actualTopScorerName, user = manual.top_scorer_player_id},
            total = totalPoints
        };
    }
}