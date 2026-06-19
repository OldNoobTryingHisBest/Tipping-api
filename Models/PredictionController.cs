using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Npgsql;
using Dapper;
using TippingApp.Api.Models;
using TippingApp.Api.Services;

[Authorize]
[ApiController]
[Route("api/[controller]")]
public class PredictionController : ControllerBase
{
    private readonly string _conn;
    private readonly ScoringService _scoring;
    private readonly SeedResolverService _resolver;

    public PredictionController(
        IConfiguration config,
        ScoringService scoring,
        SeedResolverService resolver)
    {
        _conn = config.GetConnectionString("DefaultConnection");

        if (string.IsNullOrEmpty(_conn))
        {
            throw new Exception("❌ Connection string mangler i appsettings.json");
        }

        _scoring = scoring;
        _resolver = resolver;
    }

    // ✅ POST - lagre / oppdatere tips
    [HttpPost]
    public async Task<IActionResult> Create(List<PredictionDto> predictions)
    {
        Console.WriteLine("=== INCOMING POST /prediction ===");

var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;

Console.WriteLine($"UserId from token: {userIdClaim}");

if (predictions == null)
{
    Console.WriteLine("Predictions is NULL");
}
else
{
    Console.WriteLine($"Predictions count: {predictions.Count}");

    foreach (var p in predictions)
    {
        Console.WriteLine($"Prediction: MatchId={p.MatchId}, ParticipantId={p.ParticipantId}, Score={p.PredictedHomeScore}-{p.PredictedAwayScore}");
    }
}

        var userId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier).Value);

        // ✅ OVERRIDE ALT som kommer fra frontend
        foreach (var p in predictions)
        {
            p.ParticipantId = userId;
        }

        if (predictions == null || predictions.Count == 0)
        {
            return BadRequest(new { message = "No predictions provided" });
        }

        // ✅ Sikre at alle tips er for samme spiller
        var participantId = userId;

        if (predictions.Any(p => p.ParticipantId != participantId))
        {
            return BadRequest(new { message = "Invalid participant data" });
        }

        using var conn = new NpgsqlConnection(_conn);

        // ✅ Sjekk om tipping er låst
        var startDate = await conn.ExecuteScalarAsync<DateTime>(
            "SELECT MIN(matchdate) FROM Match;"
        );

        //if (DateTime.UtcNow >= startDate)
        //{
        //    return BadRequest(new
        //    {
        //        message = "Tips are locked. Tournament has started."
        //    });
        //}

        // ✅ UPSERT (kun én prediction per kamp per spiller)
        var sql = @"
            INSERT INTO MatchPrediction (
                ParticipantId,
                MatchId,
                PredictedHomeScore,
                PredictedAwayScore,
                PredictedHomeScoreET,
                PredictedAwayScoreET,
                PredictedHomeScorePen,
                PredictedAwayScorePen
            )
            VALUES (
                @ParticipantId,
                @MatchId,
                @PredictedHomeScore,
                @PredictedAwayScore,
                @PredictedHomeScoreET,
                @PredictedAwayScoreET,
                @PredictedHomeScorePen,
                @PredictedAwayScorePen
            )
            ON CONFLICT (ParticipantId, MatchId)
            DO UPDATE SET
                PredictedHomeScore = EXCLUDED.PredictedHomeScore,
                PredictedAwayScore = EXCLUDED.PredictedAwayScore,
                PredictedHomeScoreET = EXCLUDED.PredictedHomeScoreET,
                PredictedAwayScoreET = EXCLUDED.PredictedAwayScoreET,
                PredictedHomeScorePen = EXCLUDED.PredictedHomeScorePen,
                PredictedAwayScorePen = EXCLUDED.PredictedAwayScorePen;
        ";

        await conn.ExecuteAsync(sql, predictions);
        var knockout = HttpContext.RequestServices.GetRequiredService<KnockoutService>();

        foreach (var p in predictions)
        {
            var match = await conn.QueryFirstOrDefaultAsync(@"
                SELECT *
                FROM match
                WHERE id = @id
            ", new { id = p.MatchId });

            if (match != null)
            {
                await knockout.AdvanceWinner(match, p.ParticipantId);
            }
        }
        return Ok(new { message = "Predictions saved" });
    }

    // ✅ GET - hent tips for én spiller
    //[HttpGet("participant/{participantId}")]
    //public async Task<IEnumerable<object>> GetByParticipant(int participantId)
    [Authorize]
    [HttpGet("participant")]
    public async Task<IEnumerable<object>> GetMyPredictions()
    {

        
    Console.WriteLine("=== CLAIMS ===");

    foreach (var claim in User.Claims)
    {
        Console.WriteLine($"{claim.Type} = {claim.Value}");
    }

        var userId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier).Value);
      
        using var conn = new NpgsqlConnection(_conn);
        var scoring = HttpContext.RequestServices.GetRequiredService<ScoringService>();
        var resolver = HttpContext.RequestServices.GetRequiredService<SeedResolverService>();
        var seedMap = await resolver.BuildSeedMapForUser(conn, userId);

        var data = (await conn.QueryAsync(@"
            SELECT 
                mp.matchid,
                t1.name AS home,
                t2.name AS away,
                mp.predictedhomescore,
                mp.predictedawayscore,
                mp.predictedhomescoreet,
                mp.predictedawayscoreet,
                mp.predictedhomescorepen,
                mp.predictedawayscorepen,
                m.homescore,
                m.awayscore,
                m.homescore_90,
                m.awayscore_90,
                m.stage,
                m.status,
                m.homeseed,
                m.awayseed,
                m.groupname   -- ✅ LEGG TIL DENNE
            FROM MatchPrediction mp
            LEFT JOIN Match m ON m.id = mp.matchid
            LEFT JOIN Team t1 ON t1.id = m.hometeamid
            LEFT JOIN Team t2 ON t2.id = m.awayteamid
            WHERE mp.participantid = @userId
            ORDER BY m.matchdate;
        ", new { userId })).ToList();

        var result = data.Select(d =>
        {
            string stage = (string?)d.stage ?? "GROUP";

            int points = 0;

            // ✅ ALLTID resolve lag først (samme som i den som funker)
            string? home = d.home;
            string? away = d.away;

            if (d.homeseed != null && seedMap.ContainsKey((string)d.homeseed))
                home = seedMap[(string)d.homeseed];

            if (d.awayseed != null && seedMap.ContainsKey((string)d.awayseed))
                away = seedMap[(string)d.awayseed];

            if (stage == "GROUP")
            {
                points = scoring.CalculateMatchPoints(d, d);
            }
            else
            {
                // ✅ bruk resolved lag direkte
                string? predictedHome = home;
                string? predictedAway = away;

                string? actualHome = home;
                string? actualAway = away;

                points = scoring.CalculateKnockoutMatchPoints(
                    d,
                    d,
                    predictedHome,
                    predictedAway,
                    actualHome,
                    actualAway
                );
            }

            return new
            {
                matchid = d.matchid,
                home,   // ✅ ALLTID riktig nå
                away,   // ✅ ALLTID riktig nå
                predictedhomescore = d.predictedhomescore,
                predictedawayscore = d.predictedawayscore,
                predictedhomescoreET = d.predictedhomescoreet,
                predictedawayscoreET = d.predictedawayscoreet,
                predictedhomescorePen = d.predictedhomescorepen,
                predictedawayscorePen = d.predictedawayscorepen,
                homescore = d.homescore,
                awayscore = d.awayscore,
                stage,
                status = d.status,
                groupname = d.groupname,
                points
            };
        });


        return result;
    }
    [HttpGet("participant/{participantId}")]
    public async Task<IEnumerable<object>> GetByParticipantId(int participantId)
    {
        using var conn = new NpgsqlConnection(_conn);

        var scoring = HttpContext.RequestServices.GetRequiredService<ScoringService>();
        var resolver = HttpContext.RequestServices.GetRequiredService<SeedResolverService>();

        var seedMap = await resolver.BuildSeedMapForUser(conn, participantId);

        var data = (await conn.QueryAsync(@"
            SELECT 
                mp.matchid,
                t1.name AS home,
                t2.name AS away,
                mp.predictedhomescore,
                mp.predictedawayscore,
                mp.predictedhomescoreet,
                mp.predictedawayscoreet,
                mp.predictedhomescorepen,
                mp.predictedawayscorepen,
                m.homescore,
                m.awayscore,
                m.homescore_90,
                m.awayscore_90,
                m.stage,
                m.status,
                m.homeseed,
                m.awayseed,
                m.groupname
            FROM MatchPrediction mp
            LEFT JOIN Match m ON m.id = mp.matchid
            LEFT JOIN Team t1 ON t1.id = m.hometeamid
            LEFT JOIN Team t2 ON t2.id = m.awayteamid
            WHERE mp.participantid = @participantId
            ORDER BY m.matchdate;
        ", new { participantId })).ToList();

        var result = data.Select(d =>
        {
            string stage = (string?)d.stage ?? "GROUP";

            int points = 0;

            // ✅ FLYTT DISSE UT (viktig!)
            string? home = d.home;
            string? away = d.away;

            if (d.homeseed != null && seedMap.ContainsKey((string)d.homeseed))
                home = seedMap[(string)d.homeseed];

            if (d.awayseed != null && seedMap.ContainsKey((string)d.awayseed))
                away = seedMap[(string)d.awayseed];

            if (stage == "GROUP")
            {
                points = _scoring.CalculateMatchPoints(d, d);
            }
            else
            {
                string? predictedHome = home;
                string? predictedAway = away;

                string? actualHome = home;
                string? actualAway = away;

                points = _scoring.CalculateKnockoutMatchPoints(
                    d,
                    d,
                    predictedHome,
                    predictedAway,
                    actualHome,
                    actualAway
                );
            }

            return new
            {
                matchid = d.matchid,
                home,   // ✅ BRUK DENNE
                away,   // ✅ BRUK DENNE
                predictedhomescore = d.predictedhomescore,
                predictedawayscore = d.predictedawayscore,
                predictedhomescoreET = d.predictedhomescoreet,
                predictedawayscoreET = d.predictedawayscoreet,
                predictedhomescorePen = d.predictedhomescorepen,
                predictedawayscorePen = d.predictedawayscorepen,
                homescore = d.homescore,
                awayscore = d.awayscore,
                homescore_90 = d.homescore_90,
                awayscore_90 = d.awayscore_90,
                stage,
                status = d.status,
                groupname = d.groupname,
                points
            };
        });

        return result;
    }

    [Authorize]
    [HttpGet("match/{matchId}/details")]
    public async Task<IEnumerable<object>> GetMatchDetailsWithUserTeams(int matchId)
    {
        using var conn = new NpgsqlConnection(_conn);

        var data = await conn.QueryAsync(@"
            SELECT 
                pa.name,

                mp.predicted_home_team_name AS ""predictedHomeTeamName"",
                mp.predicted_away_team_name AS ""predictedAwayTeamName"",

                mp.predictedhomescore,
                mp.predictedawayscore,

                m.homescore,
                m.awayscore,
                m.stage,
                m.status

            FROM matchprediction mp
            JOIN participant pa ON pa.id = mp.participantid
            JOIN match m ON m.id = mp.matchid

            WHERE mp.matchid = @matchId
        ", new { matchId });

        var result = data.Select(d =>
        {
            int points = 0;

            if ((string)d.stage == "GROUP")
            {
                points = _scoring.CalculateMatchPoints(d, d);
            }
            else
            {
                // ✅ bruker faktisk lag direkte nå
                points = _scoring.CalculateKnockoutMatchPoints(
                    d,
                    d,
                    d.predictedHomeTeamName,
                    d.predictedAwayTeamName,
                    d.predictedHomeTeamName,
                    d.predictedAwayTeamName
                );
            }

            return new
            {
                name = d.name,

                predictedHomeTeamName = d.predictedHomeTeamName,
                predictedAwayTeamName = d.predictedAwayTeamName,

                predictedhomescore = d.predictedhomescore,
                predictedawayscore = d.predictedawayscore,

                points
            };
        });

        return result;
    }

    // ✅ GET - hent tips for en kamp
    [HttpGet("match/{matchId}")]
    public async Task<IEnumerable<object>> GetByMatch(int matchId)
    {
        using var conn = new NpgsqlConnection(_conn);
        var scoring = HttpContext.RequestServices.GetRequiredService<ScoringService>();

        var data = await conn.QueryAsync(@"
            SELECT 
                p.name,
                t1.name AS home,
                t2.name AS away,
                mp.predictedhomescore,
                mp.predictedawayscore,
                m.homescore,
                m.awayscore,
                m.homescore_90,
                m.awayscore_90,
                m.stage,
                m.status
            FROM MatchPrediction mp
            JOIN Participant p ON p.id = mp.participantid
            JOIN Match m ON m.id = mp.matchid
            LEFT JOIN Team t1 ON t1.id = m.hometeamid
            LEFT JOIN Team t2 ON t2.id = m.awayteamid
            WHERE mp.matchid = @matchId
        ", new { matchId });

        var result = data.Select(d =>
        {
            int points = 0;

            if ((string)d.stage == "GROUP")
            {
                points = scoring.CalculateMatchPoints(d, d);
            }
            else
            {
                points = scoring.CalculateKnockoutMatchPoints(
                    d,
                    d,
                    null, null,      // ✅ VIKTIG
                    d.home,
                    d.away
                );
            }

            return new
            {
                //predictedHomeScore = d.predictedhomescore,
                //predictedAwayScore = d.predictedawayscore,
                //points
                name = d.name,
                d.matchid,
                d.home,
                d.away,
                d.predictedhomescore,
                d.predictedawayscore,
                d.homescore,
                d.awayscore,
                d.stage,
                d.status,
                points
            };
        });

        return result;
    }

    [HttpGet("history/{participantId}")]
    public async Task<IEnumerable<object>> GetHistory(int participantId)
    {
        using var conn = new NpgsqlConnection(_conn);

        var sql = @"
            SELECT 
                m.matchdate::date AS date,

                SUM(
                    CASE 
                        WHEN m.status = 'FINISHED' THEN
                            CASE 
                                WHEN mp.predictedhomescore = m.homescore 
                                AND mp.predictedawayscore = m.awayscore THEN 3
                                WHEN 
                                    (mp.predictedhomescore > mp.predictedawayscore AND m.homescore > m.awayscore)
                                OR (mp.predictedhomescore < mp.predictedawayscore AND m.homescore < m.awayscore)
                                OR (mp.predictedhomescore = mp.predictedawayscore AND m.homescore = m.awayscore)
                                THEN 1
                                ELSE 0
                            END
                        ELSE 0
                    END
                ) AS points

            FROM MatchPrediction mp
            JOIN Match m ON m.id = mp.matchid
            WHERE mp.participantid = @participantId
            GROUP BY m.matchdate::date
            ORDER BY date;
        ";

        return await conn.QueryAsync(sql, new { participantId });
    }
    [AllowAnonymous]
    [HttpGet("history/compare")]
        public async Task<IEnumerable<object>> Compare(int player1, int player2)
        {
            using var conn = new NpgsqlConnection(_conn);

            var sql = @"
                WITH points AS (
                    SELECT 
                        p.id AS participantid,
                        p.name,
                        m.matchdate::date AS date,
                        CASE 
                            WHEN m.status = 'FINISHED' THEN
                                CASE 
                                    WHEN mp.predictedhomescore = m.homescore 
                                    AND mp.predictedawayscore = m.awayscore THEN 3
                                    WHEN 
                                        (mp.predictedhomescore > mp.predictedawayscore AND m.homescore > m.awayscore)
                                    OR (mp.predictedhomescore < mp.predictedawayscore AND m.homescore < m.awayscore)
                                    OR (mp.predictedhomescore = mp.predictedawayscore AND m.homescore = m.awayscore)
                                    THEN 1
                                    ELSE 0
                                END
                            ELSE 0
                        END AS points
                    FROM MatchPrediction mp
                    JOIN Match m ON m.id = mp.matchid
                    JOIN Participant p ON p.id = mp.participantid
                    WHERE p.id IN (@player1, @player2)
                )
                SELECT participantid, name, date, SUM(points) AS points
                FROM points
                GROUP BY participantid, name, date
                ORDER BY date;
            ";

            return await conn.QueryAsync(sql, new { player1, player2 });
        }
    [HttpGet("history/ranks")]
    public async Task<IEnumerable<object>> GetRankHistory()
    {
        using var conn = new NpgsqlConnection(_conn);

        var sql = @"
            WITH points_per_match AS (
                SELECT 
                    p.id AS participantid,
                    p.name,
                    m.matchdate::date AS date,

                    CASE 
                        WHEN m.status = 'FINISHED' THEN
                            CASE 
                                WHEN mp.predictedhomescore = m.homescore 
                                AND mp.predictedawayscore = m.awayscore THEN 3
                                WHEN 
                                    (mp.predictedhomescore > mp.predictedawayscore AND m.homescore > m.awayscore)
                                OR (mp.predictedhomescore < mp.predictedawayscore AND m.homescore < m.awayscore)
                                OR (mp.predictedhomescore = mp.predictedawayscore AND m.homescore = m.awayscore)
                                THEN 1
                                ELSE 0
                            END
                        ELSE 0
                    END AS points
                FROM MatchPrediction mp
                JOIN Match m ON m.id = mp.matchid
                JOIN Participant p ON p.id = mp.participantid
            ),

            cumulative AS (
                SELECT
                    participantid,
                    name,
                    date,
                    SUM(points) OVER (
                        PARTITION BY participantid
                        ORDER BY date
                    ) AS totalpoints
                FROM points_per_match
            )

            SELECT 
                c.date,
                c.participantid,
                c.name,
                c.totalpoints,

                RANK() OVER (
                    PARTITION BY c.date
                    ORDER BY c.totalpoints DESC
                ) AS rank

            FROM cumulative c
            ORDER BY c.date, rank;
        ";

        return await conn.QueryAsync(sql);
    }    

    [HttpGet("tablepoints")]
    [Authorize]
    public async Task<IActionResult> GetTablePoints()
    {
        var participantId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier).Value);

        using var conn = new NpgsqlConnection(_conn);

        var scoring = HttpContext.RequestServices.GetRequiredService<ScoringService>();
        var groupService = HttpContext.RequestServices.GetRequiredService<GroupStandingsService>();

        // ✅ RIKTIG MATCH QUERY (viktig!)
        var matches = (await conn.QueryAsync(@"
            SELECT 
                m.id,
                t1.name AS home,
                t2.name AS away,
                m.groupname,
                m.status,
                m.homescore,
                m.awayscore
            FROM match m
            JOIN team t1 ON t1.id = m.hometeamid
            JOIN team t2 ON t2.id = m.awayteamid
        ")).ToList();

        var predictions = (await conn.QueryAsync(@"
            SELECT *
            FROM matchprediction
            WHERE participantid = @participantId
        ", new { participantId })).ToList();

        var groups = new[] { "A","B","C","D","E","F","G","H","I","J","K","L" };

        var result = new Dictionary<string, int>();

        foreach (var group in groups)
        {
            var standings = await groupService.GetStandings(group);

            var realTable = standings
                .Select(t => t.Name)
                .ToList();

            var groupMatches = matches
                .Where(m => m.groupname == group)
                .ToList();

            var groupPredictions = predictions
                .Where(p => groupMatches.Any(m => m.id == p.matchid))
                .ToList();


            var points = await scoring.CalculateTablePointsForGroup(
                groupMatches,
                groupPredictions,
                group,
                realTable,
                participantId
            );
            // ✅ LOGG HER
            
            result[group] = points;
        }

        return Ok(result);
    } 
   
    [HttpGet("knockoutpoints")]
    [Authorize]
    public async Task<IActionResult> GetKnockoutPoints()
    {
        var participantId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier).Value);

        if (participantId <= 0)
        {
            return BadRequest(new { message = "Invalid participantId" });
        }

        await using var conn = new NpgsqlConnection(_conn);

        try
        {
            // ✅ verifiser at bruker finnes
            var exists = await conn.ExecuteScalarAsync<int>(@"
                SELECT COUNT(1)
                FROM participant
                WHERE id = @participantId
            ", new { participantId });

            if (exists == 0)
            {
                return NotFound(new { message = "Participant not found" });
            }

            // ✅ kjør scoring
            var result = await _scoring.CalculateKnockoutStagePoints(conn, participantId, _resolver);

            return Ok(result);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"❌ Error in GetKnockoutPoints: {ex.Message}");

            return StatusCode(500, new
            {
                message = "Failed to calculate knockout points"
            });
        }
    }
    [HttpPost("tournament")]
    public async Task<IActionResult> SaveTournamentPrediction(TournamentPredictionDto dto)
    {
        Console.WriteLine("===== SAVE TOURNAMENT =====");

        if (dto == null)
        {
            Console.WriteLine("DTO IS NULL");
            return BadRequest("Invalid request");
        }

        Console.WriteLine($"ParticipantId: {dto.ParticipantId}");
        Console.WriteLine($"MostCardsTeam: {dto.MostCardsTeam}");
        Console.WriteLine($"TopScorerPlayerId: {dto.TopScorerPlayerId}");

        await using var conn = new NpgsqlConnection(_conn);

        // ✅ Sjekk spiller - ny metode med sikkerhet
        var userId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier).Value);
        dto.ParticipantId = userId;

         var sql = @"
            INSERT INTO tournament_prediction (
                participantid,
                most_cards_team,
                top_scorer_player_id,
                most_goals_team,
                least_goals_team,
                most_conceded_team
            )
            VALUES (
                @ParticipantId,
                @MostCardsTeam,
                @TopScorerPlayerId,
                @MostGoalsTeam,
                @LeastGoalsTeam,
                @MostConcededTeam
            )
            ON CONFLICT (participantid)
            DO UPDATE SET
                most_cards_team = EXCLUDED.most_cards_team,
                top_scorer_player_id = EXCLUDED.top_scorer_player_id,
                most_goals_team = EXCLUDED.most_goals_team,
                least_goals_team = EXCLUDED.least_goals_team,
                most_conceded_team = EXCLUDED.most_conceded_team;
        ";

        await conn.ExecuteAsync(sql, dto);

        Console.WriteLine("✅ SAVED OK");

        return Ok(new { message = "Tournament predictions saved ✅" });
    }

    [HttpGet("teamstats")]
    public async Task<IActionResult> GetTeamStats()
    {
        var participantId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier).Value);

        if (participantId <= 0)
        {
            return BadRequest(new { message = "Invalid participantId" });
        }

        await using var conn = new NpgsqlConnection(_conn);

        try
        {
            // ✅ verify user exists
            var exists = await conn.ExecuteScalarAsync<int>(@"
                SELECT COUNT(1)
                FROM participant
                WHERE id = @participantId
            ", new { participantId });

            if (exists == 0)
            {
                return NotFound(new { message = "Participant not found" });
            }

            // ✅ ✅ HENT ALLE MATCHER (GROUP + KO)
            var matches = (await conn.QueryAsync(@"
                SELECT 
                    m.id,
                    t1.name AS home,
                    t2.name AS away,
                    m.groupname,
                    m.stage,
                    m.homeseed,
                    m.awayseed,
                    m.status
                FROM match m
                LEFT JOIN team t1 ON t1.id = m.hometeamid
                LEFT JOIN team t2 ON t2.id = m.awayteamid
                ORDER BY m.matchdate
            ")).ToList<dynamic>();

            // ✅ HENT PREDICTIONS
            var predictions = (await conn.QueryAsync(@"
                SELECT 
                    participantid,
                    matchid,
                    predictedhomescore,
                    predictedawayscore
                FROM matchprediction
                WHERE participantid = @participantId
            ", new { participantId })).ToList<dynamic>();

            if (!matches.Any() || !predictions.Any())
            {
                return Ok(new
                {
                    mostGoalsTeam = "",
                    leastGoalsTeam = "",
                    mostConcededTeam = "",
                    mostGoals = 0,
                    leastGoals = 0,
                    mostConceded = 0
                });
            }

            // ✅ ✅ RESOLVE USER BRACKET
            var seedMap = await _resolver.BuildSeedMapForUser(conn, participantId);

            // ✅ ✅ CALCULATE
            var stats = _scoring.CalculateTeamStatsFromPredictions(
                matches,
                predictions,
                participantId,
                seedMap
            );

            // ✅ NULL SAFE RESPONSE
            return Ok(new
            {
                mostGoalsTeam = stats?.MostGoalsTeam ?? "",
                leastGoalsTeam = stats?.LeastGoalsTeam ?? "",
                mostConcededTeam = stats?.MostConcededTeam ?? "",

                mostGoals = stats?.MostGoals ?? 0,
                leastGoals = stats?.LeastGoals ?? 0,
                mostConceded = stats?.MostConceded ?? 0
            });
        }
        catch (Exception ex)
        {
            Console.WriteLine($"❌ Error in teamstats: {ex.Message}");

            return StatusCode(500, new
            {
                mostGoalsTeam = "",
                leastGoalsTeam = "",
                mostConcededTeam = "",
                mostGoals = 0,
                leastGoals = 0,
                mostConceded = 0
            });
        }
    }

    [HttpGet("tournament")]
    public async Task<IActionResult> GetTournamentPrediction()
    {
        var participantId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier).Value);

        await using var conn = new NpgsqlConnection(_conn);

        var data = await conn.QueryFirstOrDefaultAsync<TournamentPredictionDto>(@"
            SELECT
                participantid AS ParticipantId,
                most_cards_team AS MostCardsTeam,
                top_scorer_player_id AS TopScorerPlayerId,
                most_goals_team AS MostGoalsTeam,
                least_goals_team AS LeastGoalsTeam,
                most_conceded_team AS MostConcededTeam
            FROM tournament_prediction
            WHERE participantid = @participantId
        ", new { participantId });

        if (data == null)
        {
            return Ok(new
            {
                mostCardsTeam = (string?)null,
                topScorerPlayerId = (int?)null,
                mostGoalsTeam = (string?)null,
                leastGoalsTeam = (string?)null,
                mostConcededTeam = (string?)null
            });
        }

        return Ok(data);
    }

    [HttpGet("tournament/stats")]
    public async Task<IActionResult> GetTournamentStats()
    {
        var participantId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier).Value);


        await using var conn = new NpgsqlConnection(_conn);

        var matches = (await conn.QueryAsync(@"
            SELECT 
                m.id,
                t1.name AS home,
                t2.name AS away,
                m.groupname,
                m.stage,
                m.homeseed,
                m.awayseed,
                m.status
            FROM match m
            LEFT JOIN team t1 ON t1.id = m.hometeamid
            LEFT JOIN team t2 ON t2.id = m.awayteamid
        ")).ToList<dynamic>();

        var predictions = (await conn.QueryAsync(@"
            SELECT *
            FROM matchprediction
            WHERE participantid = @participantId
        ", new { participantId })).ToList<dynamic>();

        var seedMap = await _resolver.BuildSeedMapForUser(conn, participantId);

        var stats = _scoring.CalculateTeamStatsFromPredictions(
            matches,
            predictions,
            participantId,
            seedMap
        );

        var manual = await conn.QueryFirstOrDefaultAsync(@"
            SELECT
                most_goals_team,
                least_goals_team,
                most_conceded_team
            FROM tournament_prediction
            WHERE participantid = @participantId
        ", new { participantId });

        if (manual != null)
        {
            if (!string.IsNullOrWhiteSpace((string?)manual.most_goals_team))
            {
                stats.MostGoalsTeams = new List<string> { manual.most_goals_team };
                stats.LeastGoalsTeam = manual.least_goals_team; // ✅ MISSING LINE
            }

            if (!string.IsNullOrWhiteSpace((string?)manual.least_goals_team))
            {
                stats.LeastGoalsTeams = new List<string> { manual.least_goals_team };
                stats.LeastGoalsTeam = manual.least_goals_team;
            }

            if (!string.IsNullOrWhiteSpace((string?)manual.most_conceded_team))
            {
                stats.MostConcededTeams = new List<string> { manual.most_conceded_team };
                stats.MostConcededTeam = manual.most_conceded_team;
            }
        }


        // ✅ HENT EVENTS (til bruk for toppscorer senere)
        var events = (await conn.QueryAsync(@"
            SELECT 
                id,
                type,
                player_id
            FROM match_events
        ")).ToList<dynamic>();

        // ✅ BEREGN TOPPSCORER (ID)
        var actualTopScorerId = _scoring.CalculateTopScorerPlayerId(events);

        // ✅ HENT NAVN PÅ TOPPSCORER
        string? actualTopScorerName = null;

        if (actualTopScorerId != null)
        {
            actualTopScorerName = await conn.ExecuteScalarAsync<string>(@"
                SELECT name
                FROM players
                WHERE id = @id
            ", new { id = actualTopScorerId });
        }

        // ✅ hent cards + scorer fra DB (hvis lagret)
        var tournament = await conn.QueryFirstOrDefaultAsync(@"
            SELECT
                tp.most_cards_team,
                tp.top_scorer_player_id,
                p.name AS ""topScorerPlayerName""
            FROM tournament_prediction tp
            LEFT JOIN players p ON p.id = tp.top_scorer_player_id
            WHERE tp.participantid = @participantId
        ", new { participantId });


        return Ok(new
        {
            mostGoalsTeams = stats?.MostGoalsTeams,
            leastGoalsTeams = stats?.LeastGoalsTeams,
            mostConcededTeams = stats?.MostConcededTeams,

            mostGoalsTeam = stats?.MostGoalsTeam,
            leastGoalsTeam = stats?.LeastGoalsTeam,
            mostConcededTeam = stats?.MostConcededTeam,

            mostGoals = stats?.MostGoals,
            leastGoals = stats?.LeastGoals,
            mostConceded = stats?.MostConceded,

            mostCardsTeam = tournament?.most_cards_team,
            topScorerPlayerId = tournament?.top_scorer_player_id,
            topScorerPlayerName = tournament?.topScorerPlayerName,

            // ✅ NEW
            actualTopScorerPlayerId = actualTopScorerId,
            actualTopScorerPlayerName = actualTopScorerName
        });
    }

    [HttpPost("import-players/{teamApiId}")]
    public async Task<IActionResult> ImportPlayers(int teamApiId)
    {
        using var conn = new NpgsqlConnection(_conn);

        var http = new HttpClient();

        var apiKey = "7b6f293116663fd8f8aa1e716c713834"; // 👈 midlertidig (vi flytter senere)

        var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"https://v3.football.api-sports.io/players/squads?team={teamApiId}"
        );

        request.Headers.Add("x-apisports-key", apiKey);

        var response = await http.SendAsync(request);

        
        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync();
            Console.WriteLine("API ERROR: " + error);
            return StatusCode(500, error);
        }


        var json = await response.Content.ReadAsStringAsync();

        var doc = System.Text.Json.JsonDocument.Parse(json);

        var responseArray = doc.RootElement.GetProperty("response");

        if (responseArray.GetArrayLength() == 0)
        {
            return BadRequest("No data returned from API");
        }

        var players = responseArray[0].GetProperty("players");

        var team = await conn.QueryFirstOrDefaultAsync(@"
            SELECT id FROM team WHERE api_id = @apiId
        ", new { apiId = teamApiId });

        if (team == null)
            return BadRequest("Team not mapped");

        foreach (var p in players.EnumerateArray())
        {
            var apiId = p.GetProperty("id").GetInt32();
            var name = p.GetProperty("name").GetString();
            
            var position = p.GetProperty("position").GetString() ?? "";

            var positionShort = position switch
            {
                "Goalkeeper" => "GK",
                "Defender" => "DEF",
                "Midfielder" => "MID",
                "Attacker" => "FWD",
                _ => position
            };

            int? number = null;
            if (p.TryGetProperty("number", out var numProp))
            {
                number = numProp.GetInt32();
            }

            await conn.ExecuteAsync(@"
                INSERT INTO players (name, team_id, api_id, position, jersey_number)
                VALUES (@Name, @TeamId, @ApiId, @Position, @Number)
                ON CONFLICT (api_id)
                DO UPDATE SET
                    name = EXCLUDED.name,
                    position = EXCLUDED.position,
                    jersey_number = EXCLUDED.jersey_number;
            ", new
            {
                Name = name,
                TeamId = team.id,
                ApiId = apiId,
                Position = position,
                Number = number
            });
        }

        return Ok(new { message = "✅ Players imported successfully" });
    }

    [HttpGet("teamstats/actual")]
    public async Task<IActionResult> GetActualStats()
    {
        await using var conn = new NpgsqlConnection(_conn);

        var matches = (await conn.QueryAsync(@"
            SELECT 
                t1.name AS home,
                t2.name AS away,
                m.homescore,
                m.awayscore,
                m.status
            FROM match m
            LEFT JOIN team t1 ON t1.id = m.hometeamid
            LEFT JOIN team t2 ON t2.id = m.awayteamid
            WHERE m.status = 'FINISHED'
        ")).ToList<dynamic>();

        if (!matches.Any())
        {
            return Ok(new
            {
                mostGoalsTeams = new List<string>(),
                leastGoalsTeams = new List<string>(),
                mostConcededTeams = new List<string>(),

                mostGoals = 0,
                leastGoals = 0,
                mostConceded = 0
            });
        }

        var stats = _scoring.CalculateActualTeamStats(matches);

        var allTeams = matches
        .Where(m => m.homescore != null && m.awayscore != null)
        .SelectMany(m => new[]
        {
            new { Team = (string)m.home, Goals = (int)m.homescore },
            new { Team = (string)m.away, Goals = (int)m.awayscore }
        })
        .Where(x => !string.IsNullOrWhiteSpace(x.Team))
        .GroupBy(x => x.Team)
        .Select(g => new
        {
            team = g.Key,
            goals = g.Sum(x => x.Goals)
        })
        .OrderByDescending(x => x.goals)
        .ToList();

        var allTeamsConceded = matches
        .Where(m => m.homescore != null && m.awayscore != null)
        .SelectMany(m => new[]
        {
            new { Team = (string)m.home, Conceded = (int)m.awayscore },
            new { Team = (string)m.away, Conceded = (int)m.homescore }
        })
        .Where(x => !string.IsNullOrWhiteSpace(x.Team))
        .GroupBy(x => x.Team)
        .Select(g => new
        {
            team = g.Key,
            conceded = g.Sum(x => x.Conceded)
        })
        .OrderByDescending(x => x.conceded)
        .ToList();

        var events = (await conn.QueryAsync(@"
            SELECT 
                t.name AS team,
                e.api_event_key
            FROM match_events e
            JOIN team t ON t.api_id = e.team_api_id
            JOIN match m ON m.id = e.match_id
            WHERE m.status = 'FINISHED'
        ")).ToList<dynamic>();

        var cardStats = events
            .Where(e => !string.IsNullOrWhiteSpace((string?)e.team))
            .GroupBy(e => (string)e.team)
            .Select(g =>
            {

                int red = g.Count(e =>
                {
                    var key = ((string)e.api_event_key).ToLower();
                    return key.Contains("red");
                });

                int yellow = g.Count(e =>
                {
                    var key = ((string)e.api_event_key).ToLower();
                    return key.Contains("yellow") && !key.Contains("red");
                });

                return new
                {
                    team = g.Key,
                    score = yellow + (red * 2),
                    yellow,
                    red
                };
            })
            .OrderByDescending(x => x.score)
            .ThenByDescending(x => x.red)
            .ToList();

        var topScorers = (await conn.QueryAsync(@"
            SELECT 
                me.player_id,
                COALESCE(me.player_name, p.name) AS player,
                COUNT(*) as goals
            FROM match_events me
            LEFT JOIN players p ON p.id = me.player_id
            JOIN match m ON m.id = me.match_id
            WHERE UPPER(me.type) LIKE '%GOAL%'
            AND me.player_id IS NOT NULL
            AND m.status = 'FINISHED'
            GROUP BY me.player_id, player
            ORDER BY goals DESC
        ")).ToList<dynamic>();

        var players = (await conn.QueryAsync(@"
            SELECT id, name
            FROM players
        ")).ToList<dynamic>();

        var scorerList = (await conn.QueryAsync(@"
            SELECT 
                me.player_id,
                COALESCE(me.player_name, p.name) AS player,
                COUNT(*) as goals
            FROM match_events me
            LEFT JOIN players p ON p.id = me.player_id
            JOIN match m ON m.id = me.match_id
            WHERE UPPER(me.type) LIKE '%GOAL%'
            AND me.player_id IS NOT NULL
            AND m.status = 'FINISHED'
            GROUP BY me.player_id, player
            ORDER BY goals DESC
        ")).ToList();

        return Ok(new
        {
            mostGoalsTeams = stats.MostGoalsTeams,
            leastGoalsTeams = stats.LeastGoalsTeams,
            mostConcededTeams = stats.MostConcededTeams,

            mostGoals = stats.MostGoals,
            leastGoals = stats.LeastGoals,
            mostConceded = stats.MostConceded,

            allTeamsGoals = allTeams,
            allTeamsConceded = allTeamsConceded,
            cardStats = cardStats,
            topScorers = scorerList
        });
    }
    [HttpGet("tournament/all")]
    public async Task<IActionResult> GetAllTournamentPredictions()
    {
        await using var conn = new NpgsqlConnection(_conn);

        // ✅ hent alle deltagere
        var participants = (await conn.QueryAsync(@"
            SELECT id, name
            FROM participant
        ")).ToList();

        var results = new List<object>();

        foreach (var p in participants)
        {
            int participantId = p.id;

            // ✅ hent matcher
            var matches = (await conn.QueryAsync(@"
                SELECT 
                    m.id,
                    t1.name AS home,
                    t2.name AS away,
                    m.groupname,
                    m.stage,
                    m.homeseed,
                    m.awayseed,
                    m.status
                FROM match m
                LEFT JOIN team t1 ON t1.id = m.hometeamid
                LEFT JOIN team t2 ON t2.id = m.awayteamid
            ")).ToList<dynamic>();

            // ✅ hent predictions
            var predictions = (await conn.QueryAsync(@"
                SELECT *
                FROM matchprediction
                WHERE participantid = @participantId
            ", new { participantId })).ToList<dynamic>();

            // ✅ seed resolver
            var seedMap = await _resolver.BuildSeedMapForUser(conn, participantId);

            // ✅ MAGIC: beregn stats
            var stats = _scoring.CalculateTeamStatsFromPredictions(
                matches,
                predictions,
                participantId,
                seedMap
            );

            // ✅ hent manual + toppscorer
            var manual = await conn.QueryFirstOrDefaultAsync(@"
                SELECT
                    most_cards_team,
                    top_scorer_player_id,
                    most_goals_team,
                    least_goals_team,
                    most_conceded_team
                FROM tournament_prediction
                WHERE participantid = @participantId
            ", new { participantId });

            string? topScorerName = null;

            if (manual?.top_scorer_player_id != null)
            {
                topScorerName = await conn.ExecuteScalarAsync<string>(@"
                    SELECT name FROM players WHERE id = @id
                ", new { id = manual.top_scorer_player_id });
            }

            results.Add(new
            {
                name = p.name,

                // ✅ PRIORITER DB
                mostGoalsTeam = !string.IsNullOrWhiteSpace((string?)manual?.most_goals_team)
                    ? manual.most_goals_team
                    : stats?.MostGoalsTeam,

                leastGoalsTeam = !string.IsNullOrWhiteSpace((string?)manual?.least_goals_team)
                    ? manual.least_goals_team
                    : stats?.LeastGoalsTeam,

                mostConcededTeam = !string.IsNullOrWhiteSpace((string?)manual?.most_conceded_team)
                    ? manual.most_conceded_team
                    : stats?.MostConcededTeam,

                // ✅ uendret
                mostCardsTeam = manual?.most_cards_team,
                topScorerPlayerName = topScorerName
            });
        }

        return Ok(results);
    }
    [HttpGet("tournament/points")]
    public async Task<IActionResult> GetTournamentPoints()
    {
        var participantId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier).Value);

        await using var conn = new NpgsqlConnection(_conn);

        var result = await _scoring.CalculateTournamentBreakdown(conn, participantId, _resolver);

        return Ok(result);
    }
    [HttpGet("tournament/leaderboard")]
    public async Task<IActionResult> GetTournamentLeaderboard()
    {
        await using var conn = new NpgsqlConnection(_conn);

        // ✅ hent alle deltagere
        var participants = (await conn.QueryAsync(@"
            SELECT id, name
            FROM participant
        ")).ToList();

        var results = new List<object>();

        foreach (var p in participants)
        {
            int participantId = p.id;

            // ✅ bruk DIN eksisterende logikk (ingen ny beregning!)
            dynamic breakdown = await _scoring.CalculateTournamentBreakdown(
                conn,
                participantId,
                _resolver
            );

            results.Add(new
            {
                name = p.name,

                // ✅ denne MÅ være med (brukes i frontend)
                isFinalFinished = breakdown.isFinalFinished,

                mostGoals = breakdown.mostGoals,
                leastGoals = breakdown.leastGoals,
                mostConceded = breakdown.mostConceded,
                mostCards = breakdown.mostCards,
                topScorer = breakdown.topScorer
            });
        }

        return Ok(results);
    }

}