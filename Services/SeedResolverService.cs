using Dapper;
using Npgsql;
using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;

public class TableRow
{
    public int Points;
    public int GoalsFor;
    public int GoalsAgainst;
    public int Wins;
    public int Draws;
    public int Losses;
    public int Played;
    public int Rank;
}

public class SeedResolverService
{
    private readonly AnnexCProvider _annexC;

    public SeedResolverService(IConfiguration config, AnnexCProvider annexC)
    {
        _annexC = annexC;
    }

    // =============================
    // ✅ GLOBAL (FASIT)
    // =============================
    public async Task<Dictionary<string, string>> BuildSeedMap(NpgsqlConnection conn)
    {
        var result = new Dictionary<string, string>();

        var groups = await conn.QueryAsync<string>(@"
            SELECT DISTINCT groupname 
            FROM match 
            WHERE groupname IS NOT NULL
        ");

        foreach (var group in groups)
        {
            var isFinished = await IsGroupFinished(group, conn);

            //if (!isFinished)
            //{
                // ❗ IKKE sett seeds ennå – behold "1A", "2A" etc
            //    continue;
            //}

            var table = (await GetGroupTable(group, conn)).ToList();
            var matches = (await GetGroupMatches(group, conn)).ToList();

            var sorted = SortTable(table, matches);

            if (sorted.Count >= 1) result[$"1{group}"] = sorted[0].Name;
            if (sorted.Count >= 2) result[$"2{group}"] = sorted[1].Name;
            if (sorted.Count >= 3) result[$"3{group}"] = sorted[2].Name;
        }

        var thirds = await BuildThirdPlaceSlots(conn);
        foreach (var kv in thirds) result[kv.Key] = kv.Value;

        // ✅ BUILD KNOCKOUT FOR FASIT (NY)
        var knockoutMatches = (await conn.QueryAsync(@"
            SELECT id, homeseed, awayseed, homescore_90, awayscore_90, homescore_et, awayscore_et, homescore_pen, awayscore_pen
            FROM match
            WHERE stage != 'GROUP'
            ORDER BY 
            CASE stage
                WHEN 'R32' THEN 1
                WHEN 'R16' THEN 2
                WHEN 'QF' THEN 3
                WHEN 'SEMI' THEN 4
                WHEN '3RD' THEN 5
                WHEN 'FINAL' THEN 6
            END
        ")).ToList();

        for (int i = 0; i < 10; i++)
        {
            var keysToRemove = result.Keys
                .Where(k => k.StartsWith("Winner") || k.StartsWith("Loser"))
                .ToList();

            foreach (var key in keysToRemove)
                result.Remove(key);

            foreach (var m in knockoutMatches)
            {
                string? home = null;
                string? away = null;

                if (m.homeseed != null && result.ContainsKey((string)m.homeseed))
                    home = result[(string)m.homeseed];

                if (m.awayseed != null && result.ContainsKey((string)m.awayseed))
                    away = result[(string)m.awayseed];

                if (home == null || away == null)
                    continue;

                int totalHome =
                    (m.homescore_90 ?? 0) +
                    (m.homescore_et ?? 0);

                int totalAway =
                    (m.awayscore_90 ?? 0) +
                    (m.awayscore_et ?? 0);

                string? winner = null;

                if (m.homescore_pen != null && m.awayscore_pen != null)
                {
                    winner = m.homescore_pen > m.awayscore_pen ? home : away;
                }
                else if (totalHome > totalAway)
                {
                    winner = home;
                }
                else if (totalAway > totalHome)
                {
                    winner = away;
                }

                if (winner != null)
                {
                    result[$"Winner {m.id}"] = winner;

                    var loser = winner == home ? away : home;
                    result[$"Loser {m.id}"] = loser;
                }
            }
        }

        return result;
    }

    // =============================
    // ✅ USER
    // =============================
    public async Task<Dictionary<string, string>> BuildSeedMapForUser(NpgsqlConnection conn, int participantId)
    {
        var result = new Dictionary<string, string>();

        var groups = await conn.QueryAsync<string>(@"
            SELECT DISTINCT groupname 
            FROM match 
            WHERE groupname IS NOT NULL
        ");

        foreach (var group in groups)
        {
            var table = await GetUserGroupTable(group, participantId, conn);
            var matches = await GetUserGroupMatches(group, participantId, conn);

            var sorted = SortUserTable(table, matches);

            if (sorted.Count >= 1) result[$"1{group}"] = sorted[0].Name;
            if (sorted.Count >= 2) result[$"2{group}"] = sorted[1].Name;
            if (sorted.Count >= 3) result[$"3{group}"] = sorted[2].Name;

        }

        var thirds = await BuildThirdPlaceSlotsForUser(conn, participantId);
        foreach (var kv in thirds) result[kv.Key] = kv.Value;

        // ✅ BYGG KNOCKOUT BASERT PÅ SEEDS + PREDICTION
        var knockoutMatches = (await conn.QueryAsync(@"
            SELECT id, homeseed, awayseed, stage
            FROM match
            WHERE stage != 'GROUP'
            ORDER BY 
            CASE stage
                WHEN 'R32' THEN 1
                WHEN 'R16' THEN 2
                WHEN 'QF' THEN 3
                WHEN 'SEMI' THEN 4
                WHEN '3RD' THEN 5
                WHEN 'FINAL' THEN 6
            END
        ")).ToList();

        bool hasAnyKnockoutPrediction = await conn.ExecuteScalarAsync<int>(@"
            SELECT COUNT(*)
            FROM matchprediction mp
            JOIN match m ON m.id = mp.matchid
            WHERE mp.participantid = @participantId
            AND m.stage != 'GROUP'
            AND mp.predictedhomescore IS NOT NULL
            AND mp.predictedawayscore IS NOT NULL
        ", new { participantId }) > 0;

        for (int i = 0; i < 10; i++)
        {
            // 🔥 VERY IMPORTANT: fjern gamle knockout values
            var keysToRemove = result.Keys
                .Where(k => k.StartsWith("Winner") || k.StartsWith("Loser"))
                .ToList();

            foreach (var key in keysToRemove)
                result.Remove(key);
            
            if (!hasAnyKnockoutPrediction)
            {
                //return result; // stopper før knockout
                break;
            }

            foreach (var m in knockoutMatches)
            {
                string? home = null;
                string? away = null;

                if (m.homeseed != null && result.ContainsKey((string)m.homeseed))
                    home = result[(string)m.homeseed];

                if (m.awayseed != null && result.ContainsKey((string)m.awayseed))
                    away = result[(string)m.awayseed];

                if (home == null || away == null)
                    continue;

                var prediction = await conn.QueryFirstOrDefaultAsync(@"
                    SELECT 
                        predictedhomescore, 
                        predictedawayscore,
                        predictedhomescoreet,
                        predictedawayscoreet,
                        predictedhomescorepen,
                        predictedawayscorepen
                    FROM matchprediction
                    WHERE (matchid = @matchId OR matchid = @sourceMatchId)
                    AND participantid = @participantId
                    LIMIT 1
                ", new { 
                    matchId = (int)m.id,
                    sourceMatchId = (int?)m.sourcematchid,
                    participantId = participantId
                });

                if (
                    prediction == null ||
                    prediction.predictedhomescore == null ||
                    prediction.predictedawayscore == null
                )
                {
                    continue;
                }

                string? winner = null;

                // ✅ 90 min
                int h90 = prediction.predictedhomescore ?? 0;
                int a90 = prediction.predictedawayscore ?? 0;

                // ✅ ET
                int hET = prediction.predictedhomescoreet ?? 0;
                int aET = prediction.predictedawayscoreet ?? 0;

                // ✅ Penalty
                int? hPen = prediction.predictedhomescorepen;
                int? aPen = prediction.predictedawayscorepen;

                // ✅ total etter ET
                int totalHome = h90 + hET;
                int totalAway = a90 + aET;

                if (hPen != null && aPen != null)
                {
                    // ✅ Straffer avgjør
                    winner = hPen > aPen ? home : away;
                }
                else if (totalHome != totalAway)
                {
                    // ✅ ET avgjør
                    winner = totalHome > totalAway ? home : away;
                }

                if (winner != null)
                {
                    result[$"Winner {m.id}"] = winner;

                    var loser = winner == home ? away : home;
                    result[$"Loser {m.id}"] = loser;
                }
            }
        }


        return result;
    }

    // =============================
    // ✅ SORT (FASIT)
    // =============================
    private List<GroupTableDto> SortTable(List<GroupTableDto> table, List<dynamic> matches)
    {
        return table
            .OrderByDescending(t => t.Points)
            .ThenByDescending(t => GetHeadToHeadPoints(t, table, matches))
            .ThenByDescending(t => t.GoalDiff)
            .ThenByDescending(t => t.GoalsFor)
            .ThenByDescending(t => t.FifaRank)
            .ToList();
    }

    // =============================
    // ✅ SORT (USER)
    // =============================
    public List<GroupTableDto> SortUserTable(List<GroupTableDto> table, List<dynamic> matches)
    {
 
        var computed = table.Select(t => new
        {
            Team = t,
            H2H = GetHeadToHeadPointsUser(t, table, matches)
        }).ToList();


        var sorted = computed
            .OrderByDescending(x => x.Team.Points)
            .ThenByDescending(x => x.H2H)
            .ThenByDescending(x => x.Team.GoalDiff)
            .ThenByDescending(x => x.Team.GoalsFor)
            .ThenByDescending(x => x.Team.FifaRank)
            .Select(x => x.Team)
            .ToList();

        return sorted;
    }


    // =============================
    // ✅ GROUP TABLE (FASIT)
    // =============================
    public async Task<IEnumerable<GroupTableDto>> GetGroupTable(string group, NpgsqlConnection conn)
    {
        return await conn.QueryAsync<GroupTableDto>(@"
        SELECT 
            t.name,
            m.groupname AS GroupName,
            t.fifarank AS FifaRank,
            SUM(CASE 
                WHEN m.hometeamid=t.id AND m.homescore>m.awayscore THEN 3
                WHEN m.awayteamid=t.id AND m.awayscore>m.homescore THEN 3
                WHEN m.homescore=m.awayscore THEN 1 
                ELSE 0 END) AS Points,
            SUM(CASE WHEN m.hometeamid=t.id THEN m.homescore ELSE m.awayscore END) AS GoalsFor,
            SUM(CASE WHEN m.hometeamid=t.id THEN m.awayscore ELSE m.homescore END) AS GoalsAgainst
        FROM team t
        JOIN match m ON m.hometeamid=t.id OR m.awayteamid=t.id
        WHERE m.groupname=@group
        GROUP BY t.name, t.fifarank, m.groupname
        ", new { group });
    }

    // =============================
    // ✅ USER TABLE
    // =============================
    public async Task<List<GroupTableDto>> GetUserGroupTable(string group, int participantId, NpgsqlConnection conn)
    {
        var matches = await conn.QueryAsync(@"
            SELECT 
                t1.name AS home,
                t2.name AS away,
                t1.fifarank AS homerank,
                t2.fifarank AS awayrank,
                p.predictedhomescore,
                p.predictedawayscore
            FROM match m
            JOIN matchprediction p ON p.matchid = m.id
            JOIN team t1 ON t1.id = m.hometeamid
            JOIN team t2 ON t2.id = m.awayteamid
            WHERE m.groupname = @group AND p.participantid = @participantId
        ", new { group, participantId });

        var table = new Dictionary<string, TableRow>();

        foreach (var m in matches)
        {
            if (m.predictedhomescore == null || m.predictedawayscore == null)
                continue;

            void init(string team, int rank)
            {
                if (!table.ContainsKey(team))
                {
                    table[team] = new TableRow
                    {
                        Rank = rank
                    };
                }
            }

            init(m.home, (int)m.homerank);
            init(m.away, (int)m.awayrank);

            var home = table[m.home];
            var away = table[m.away];

            int hg = m.predictedhomescore;
            int ag = m.predictedawayscore;

            // ✅ goals
            home.GoalsFor += hg;
            home.GoalsAgainst += ag;

            away.GoalsFor += ag;
            away.GoalsAgainst += hg;

            home.Played++;
            away.Played++;

            if (hg > ag)
            {
                home.Points += 3;
                home.Wins++;
                away.Losses++;
            }
            else if (ag > hg)
            {
                away.Points += 3;
                away.Wins++;
                home.Losses++;
            }
            else
            {
                home.Points++;
                away.Points++;
                home.Draws++;
                away.Draws++;
            }

            //table[m.home] = (homePts, homeGf, homeGa, homeW, homeD, homeL, homePlayed, home.rank);
            //table[m.away] = (awayPts, awayGf, awayGa, awayW, awayD, awayL, awayPlayed, away.rank);
        }

        return table.Select(t => new GroupTableDto
        {
            Name = t.Key,
            Points = t.Value.Points,
            GoalsFor = t.Value.GoalsFor,
            GoalsAgainst = t.Value.GoalsAgainst,
            Wins = t.Value.Wins,
            Draws = t.Value.Draws,
            Losses = t.Value.Losses,
            Played = t.Value.Played,
            FifaRank = t.Value.Rank
        }).ToList();
    }

    // =============================
    // ✅ MATCHES
    // =============================
    public async Task<IEnumerable<dynamic>> GetGroupMatches(string group, NpgsqlConnection conn)
    {
        return await conn.QueryAsync(@"
            SELECT 
                t1.name as home,
                t2.name as away,
                m.homescore,
                m.awayscore,
                m.status
            FROM match m
            JOIN team t1 ON t1.id = m.hometeamid
            JOIN team t2 ON t2.id = m.awayteamid
            WHERE m.groupname = @group
        ", new { group });
    }
    // =============================
    // ✅ Finn BRUKER-kamper
    // =============================
    public async Task<List<dynamic>> GetUserGroupMatches(
        string group, 
        int participantId, 
        NpgsqlConnection conn)
    {
        return (await conn.QueryAsync(@"
            SELECT 
                t1.name as home,
                t2.name as away,
                p.predictedhomescore as homescore,
                p.predictedawayscore as awayscore
            FROM match m
            JOIN matchprediction p ON p.matchid = m.id
            JOIN team t1 ON t1.id = m.hometeamid
            JOIN team t2 ON t2.id = m.awayteamid
            WHERE m.groupname = @group 
            AND p.participantid = @participantId
        ", new { group, participantId })).ToList();
    }

    // =============================
    // ✅ H2H FASIT
    // =============================
    public int GetHeadToHeadPoints(GroupTableDto team, List<GroupTableDto> allTeams, List<dynamic> matches)
    {
        var tied = allTeams.Where(t => t.Points == team.Points).ToList();
        if (tied.Count <= 1) return 0;

        int pts = 0;

        foreach (var op in tied)
        {
            if (op.Name == team.Name) continue;

            
            var m = matches.FirstOrDefault(x =>
                x.status == "FINISHED" &&   // ✅ KRITISK FIX
                (
                    (x.home == team.Name && x.away == op.Name) ||
                    (x.home == op.Name && x.away == team.Name)
                ));

            if (m == null) continue;

            int hg = (int?)m.homescore ?? 0;
            int ag = (int?)m.awayscore ?? 0;

            if (m.home == team.Name && hg > ag) pts += 3;
            else if (m.away == team.Name && ag > hg) pts += 3;
            else if (hg == ag) pts += 1;
        }

        return pts;
    }

    // =============================
    // ✅ H2H USER
    // =============================
    private int GetHeadToHeadPointsUser(GroupTableDto team, List<GroupTableDto> all, List<dynamic> matches)
    {
        var tied = all.Where(t => t.Points == team.Points).ToList();
        if (tied.Count <= 1) return 0;

        int pts = 0;

        foreach (var op in tied)
        {
            if (op.Name == team.Name) continue;

            var m = matches.FirstOrDefault(x =>
                (x.home == team.Name && x.away == op.Name) ||
                (x.home == op.Name && x.away == team.Name));

            if (m == null)
            {
                continue;
            }

            int hg = (int?)m.homescore ?? 0;
            int ag = (int?)m.awayscore ?? 0;


            if (m.home == team.Name && hg > ag)
            {
                pts += 3;
            }
            else if (m.away == team.Name && ag > hg)
            {
                pts += 3;
            }
            else if (hg == ag)
            {
                pts += 1;
            }
        }

        return pts;
    }

    // =============================
    // ✅ 3RD (FASIT / USER) – behold dine hvis de funker
    // =============================
    public async Task<Dictionary<string, string>> BuildThirdPlaceSlots(NpgsqlConnection conn)
    {
        var result = new Dictionary<string, string>();

        // ✅ hent alle grupper
        var groups = await conn.QueryAsync<string>(@"
            SELECT DISTINCT groupname 
            FROM match 
            WHERE groupname IS NOT NULL
        ");

        var thirdPerGroup = new List<GroupTableDto>();

        foreach (var group in groups)
        {
            var isFinished = await IsGroupFinished(group, conn);

            //if (!isFinished)
            //{
                // ❗ IKKE bruk denne gruppa i 3.plass-ranking
              //  continue;
            //}

            var table = (await GetGroupTable(group, conn)).ToList();
            var matches = (await GetGroupMatches(group, conn)).ToList();

            var sorted = table
                .OrderByDescending(t => t.Points)
                .ThenByDescending(t => GetHeadToHeadPoints(t, table, matches))
                .ThenByDescending(t => t.GoalDiff)
                .ThenByDescending(t => t.GoalsFor)
                .ThenByDescending(t => t.FifaRank)
                .ToList();

            if (sorted.Count >= 3)
            {
                thirdPerGroup.Add(new GroupTableDto
                {
                    Name = sorted[2].Name,
                    Points = sorted[2].Points,
                    GoalsFor = sorted[2].GoalsFor,
                    GoalsAgainst = sorted[2].GoalsAgainst,
                    FifaRank = sorted[2].FifaRank,
                    GroupName = group
                });
            }
        }

        if (thirdPerGroup.Count < groups.Count())
        {
            // ❗ ikke alle grupper er ferdige
            return result;
        }

        // ✅ finn beste 8 treere (global ranking)
        var bestThird = thirdPerGroup
            .OrderByDescending(t => t.Points)
            .ThenByDescending(t => t.GoalDiff)
            .ThenByDescending(t => t.GoalsFor)
            .ThenByDescending(t => t.FifaRank)
            .Take(8)
            .ToList();

        // ✅ LAG KEY FOR ANNEX C (kun gruppene)
        // eksempel: "B,C,D,F,G,H,J,L"
        var key = string.Join(",", bestThird
            .Select(t => t.GroupName)
            .OrderBy(g => g));

        var matchesWithThird = await conn.QueryAsync<(string homeseed, string awayseed)>(@"
            SELECT homeseed, awayseed
            FROM match
            WHERE homeseed LIKE '1%' AND awayseed LIKE '3%'
            ORDER BY homeseed
        ");

        var slots = matchesWithThird
            .Select(m => m.awayseed)
            .ToList();

        // ✅ hent riktig bracket mapping
        if (_annexC.TryGetMapping(key, out var mapping))
        {
            for (int i = 0; i < mapping.Length; i++)
            {
                var group = mapping[i];
                var team = bestThird.First(t => t.GroupName == group);

                var slot = slots[i];                 // ✅ NY

                result[slot] = team.Name;            // ✅ FIX
            }
        }
        return result;
    }

    public async Task<Dictionary<string, string>> BuildThirdPlaceSlotsForUser(NpgsqlConnection conn, int participantId)
    {
        var result = new Dictionary<string, string>();

        var groups = await conn.QueryAsync<string>(@"
            SELECT DISTINCT groupname 
            FROM match 
            WHERE groupname IS NOT NULL
        ");

        var thirdList = new List<dynamic>();

        foreach (var group in groups)
        {
            var table = await GetUserGroupTable(group, participantId, conn);
            
            // ✅ RIKTIG
            var matches = await GetUserGroupMatches(group, participantId, conn);
            ////var matches = (await GetGroupMatches(group, conn)).ToList();

            var sorted = SortUserTable(table, matches);

            if (sorted.Count >= 3)
            {
                thirdList.Add(new
                {
                    name = sorted[2].Name,
                    group = group,
                    pts = sorted[2].Points,
                    diff = sorted[2].GoalDiff,
                    goals = sorted[2].GoalsFor,
                    fifa = sorted[2].FifaRank
                });
            }
        }

        var best = thirdList
            .OrderByDescending(t => t.pts)
            .ThenByDescending(t => t.diff)
            .ThenByDescending(t => t.goals)
            .ThenByDescending(t => t.fifa)
            .Take(8)
            .ToList();

        var key = string.Join(",", best.Select(t => (string)t.group).OrderBy(x => x));

        var matchesWithThird = await conn.QueryAsync<(string homeseed, string awayseed)>(@"
            SELECT homeseed, awayseed
            FROM match
            WHERE homeseed LIKE '1%' AND awayseed LIKE '3%'
            ORDER BY homeseed
        ");

        var slots = matchesWithThird
            .Select(m => m.awayseed)
            .ToList();

        if (_annexC.TryGetMapping(key, out var mapping))
        {
            for (int i = 0; i < mapping.Length; i++)
            {
                var group = mapping[i]; // f.eks "D"
                var team = best.FirstOrDefault(t => t.group == group);

                var slot = slots[i]; // ✅ dynamisk fra DB
 
                if (team != null)
                {
                    result[slot] = team.name;
                }
                // ✅ riktig
            }
        }
        return result;
    }
        public async Task<Dictionary<string, List<string>>> BuildProgressionFromSeedMap(
        NpgsqlConnection conn,
        Dictionary<string, string> seedMap)
    {
        var result = new Dictionary<string, List<string>>
        {
            { "R32", new List<string>() },
            { "R16", new List<string>() },
            { "QF", new List<string>() },
            { "SF", new List<string>() },
            { "FINAL", new List<string>() },
            { "WINNER", new List<string>() },
            { "3RD", new List<string>() }
        };

        // ✅ hent alle knockout matcher med seeds
        var matches = (await conn.QueryAsync(@"
            SELECT id, stage, homeseed, awayseed
            FROM match
            WHERE stage != 'GROUP'
        ")).ToList();

        foreach (var m in matches)
        {
            string stage = ((string)m.stage).ToUpper();

            string? home = null;
            string? away = null;

            var homeSeed = (string?)m.homeseed;
            var awaySeed = (string?)m.awayseed;

            if (!string.IsNullOrEmpty(homeSeed) && seedMap.ContainsKey(homeSeed))
                home = seedMap[homeSeed];

            if (!string.IsNullOrEmpty(awaySeed) && seedMap.ContainsKey(awaySeed))
                away = seedMap[awaySeed];

            if (home == null || away == null)
                continue;

            // ✅ legg lagene i riktig runde
            if (result.ContainsKey(stage))
            {
                result[stage].Add(home);
                result[stage].Add(away);
            }

            // ✅ også håndter winner / loser seed
            var winnerKey = $"Winner {m.id}";
            var loserKey = $"Loser {m.id}";

            if (seedMap.ContainsKey(winnerKey))
            {
                if (stage == "FINAL")
                {
                    result["WINNER"].Add(seedMap[winnerKey]);
                }
                else if (stage == "3RD")
                {
                    result["3RD"].Add(seedMap[winnerKey]);
                }
            }
        }

        // ✅ fjern duplicates (viktig!)
        foreach (var key in result.Keys.ToList())
        {
            result[key] = result[key]
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        return result;
    }

    
    private async Task<bool> IsGroupFinished(string group, NpgsqlConnection conn)
    {
        var remaining = await conn.ExecuteScalarAsync<int>(@"
            SELECT COUNT(*)
            FROM match
            WHERE groupname = @group
            AND status != 'FINISHED'
        ", new { group });

        return remaining == 0;
    }

}