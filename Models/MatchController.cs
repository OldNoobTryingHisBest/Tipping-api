using Microsoft.AspNetCore.Mvc;
using Npgsql;
using Dapper;
using TippingApp.Api.DTOs;
using TippingApp.Api.Services;
using Microsoft.AspNetCore.Authorization;
using System.Security.Claims;

[ApiController]
[Route("api/[controller]")]
public class MatchController : ControllerBase
{
    private readonly string _conn;
    private readonly SeedResolverService _resolver;
    private readonly KnockoutService _knockout;
    private readonly GroupStandingsService _groupStandings;

    public MatchController(IConfiguration config, SeedResolverService resolver,KnockoutService knockout,GroupStandingsService groupStandings)
    {
        _resolver = resolver;
        _knockout = knockout;
        _groupStandings = groupStandings;
        _conn = config.GetConnectionString("DefaultConnection");

        if (string.IsNullOrEmpty(_conn))
        {
            throw new Exception("Connection string mangler i appsettings.json");
        }
    }

    // ✅ hent alle kamper
    [HttpGet]
    public async Task<IEnumerable<object>> Get()
    {
        using var conn = new NpgsqlConnection(_conn);

        var sql = @"
            SELECT
                m.id,
                t1.name AS home,
                t2.name AS away,
                m.matchdate,
                m.homescore,
                m.awayscore,
                m.status,
                m.groupname,
                m.stage,
                m.homeseed,
                m.awayseed
            FROM Match m
            LEFT JOIN Team t1 ON t1.id = m.hometeamid
            LEFT JOIN Team t2 ON t2.id = m.awayteamid
            ORDER BY m.matchdate;
        ";

        return await conn.QueryAsync(sql);
    }

    // ✅ hent én kamp
    [HttpGet("{id:int}")]
    public async Task<object> GetMatch(int id, [FromQuery] int? participantId)
    {
        using var conn = new NpgsqlConnection(_conn);

        var match = await conn.QueryFirstOrDefaultAsync(@"
            SELECT * FROM match WHERE id = @id
        ", new { id });

        if (match == null)
            return NotFound();

        var seedMap = participantId != null
            ? await _resolver.BuildSeedMapForUser(conn, participantId.Value)
            : await _resolver.BuildSeedMap(conn);

        string home = null;
        string away = null;

        int? homeTeamApiId = null;
        int? awayTeamApiId = null;

        // ✅ HOME
        if (match.hometeamid != null)
        {
            var homeData = await conn.QueryFirstOrDefaultAsync(@"
                SELECT name, api_id 
                FROM team 
                WHERE id = @id
            ", new { id = match.hometeamid });

            if (homeData != null)
            {
                home = homeData.name;
                homeTeamApiId = homeData.api_id;
            }
        }
        else if (match.homeseed != null && seedMap.ContainsKey((string)match.homeseed))
        {
            home = seedMap[(string)match.homeseed];
        }

        // ✅ FINAL FALLBACK
        if (home == null && match.homeseed != null)
        {
            home = match.homeseed;
        }


        // ✅ AWAY
        if (match.awayteamid != null)
        {
            var awayData = await conn.QueryFirstOrDefaultAsync(@"
                SELECT name, api_id 
                FROM team 
                WHERE id = @id
            ", new { id = match.awayteamid });

            if (awayData != null)
            {
                away = awayData.name;
                awayTeamApiId = awayData.api_id;
            }
        }
        else if (match.awayseed != null && seedMap.ContainsKey((string)match.awayseed))
        {
            away = seedMap[(string)match.awayseed];
        }
        
        // ✅ FINAL FALLBACK
        if (away == null && match.awayseed != null)
        {
            away = match.awayseed;
        }


        return new
        {
            match.id,
            home,
            away,
            homeTeamApiId,   // ✅ NY!
            awayTeamApiId,   // ✅ NY!
            match.matchdate,
            match.stage,
            match.status,
            match.homescore,
            match.awayscore,
            match.homescore_90,
            match.awayscore_90,
            match.homescore_et,
            match.awayscore_et,
            match.homescore_pen,
            match.awayscore_pen
        };
    }

    // ✅ HENT EVENTS FOR EN KAMP
    [HttpGet("{id:int}/events")]
    public async Task<IEnumerable<MatchEventDto>> GetMatchEvents(int id)
    {
        using var conn = new NpgsqlConnection(_conn);

        var sql = @"
            SELECT 
                e.id,
                e.type,
                e.minute,
                e.detail,
                e.extra_time AS ""extraTime"",
                COALESCE(e.player_name, p.name) AS ""playerName"",
                e.team AS ""team"",
                e.team_api_id AS ""teamId"",
                e.api_event_key AS ""apiEventKey""
            FROM match_events e
            LEFT JOIN players p ON p.id = e.player_id
            WHERE e.match_id = @id
            ORDER BY e.minute ASC, COALESCE(e.extra_time, 0)
        ";

        return await conn.QueryAsync<MatchEventDto>(sql, new { id });
    }

    // ✅ lås tipping
    [HttpGet("status")]
    public async Task<object> GetStatus()
    {
        using var conn = new NpgsqlConnection(_conn);

        var startDate = await conn.ExecuteScalarAsync<DateTime>(
            "SELECT MIN(matchdate) FROM Match;"
        );

        return new
        {
            locked = DateTime.UtcNow >= startDate
        };
    }

    // ✅ dagens eller kommende kamper
    [HttpGet("today")]
    public async Task<IEnumerable<object>> GetTodayMatches()
    {
        using var conn = new NpgsqlConnection(_conn);

        var sql = @"
            WITH today_matches AS (
                SELECT * FROM Match
                WHERE matchdate::date = CURRENT_DATE
            ),
            next_matches AS (
                SELECT * FROM Match
                WHERE matchdate::date > CURRENT_DATE
                ORDER BY matchdate
                LIMIT 5
            )
            SELECT 
                m.id,
                t1.name AS home,
                t2.name AS away,
                m.matchdate,
                m.stage,
                m.groupname,
                m.homescore,
                m.awayscore,
                m.status,
                CASE 
                    WHEN m.matchdate::date = CURRENT_DATE THEN 'TODAY'
                    ELSE 'UPCOMING'
                END AS type
            FROM (
                SELECT * FROM today_matches
                UNION
                SELECT * FROM next_matches 
                WHERE NOT EXISTS (SELECT 1 FROM today_matches)
            ) m
            JOIN Team t1 ON t1.id = m.hometeamid
            JOIN Team t2 ON t2.id = m.awayteamid
            ORDER BY m.matchdate;
        ";

        return await conn.QueryAsync(sql);
    }
    [HttpGet("group/{groupName}")]
    public async Task<IEnumerable<GroupTableDto>> GetGroupTable(string groupName)
    {
        return await _groupStandings.GetStandings(groupName);
    }
  
    [HttpGet("best-third")]
    public async Task<IEnumerable<GroupTableDto>> GetBestThirdPlacedTeams()
    {
        using var conn = new NpgsqlConnection(_conn);

        // ✅ 1. Hent ALLE grupper
        var groups = await conn.QueryAsync<string>(@"
            SELECT DISTINCT groupname 
            FROM Match
            WHERE groupname IS NOT NULL
        ");

        var thirdPlacedTeams = new List<GroupTableDto>();

        foreach (var group in groups)
        {
            var standings = await _groupStandings.GetStandings(group);

            if (standings.Count >= 3)
            {
                thirdPlacedTeams.Add(standings[2]);
            }
        }

        // ✅ GLOBAL SORTERING (IKKE head-to-head)
        var bestThird = thirdPlacedTeams
            .OrderByDescending(t => t.Points)
            .ThenByDescending(t => t.GoalDiff)
            .ThenByDescending(t => t.GoalsFor)
            .ThenByDescending(t => t.FifaRank)
            .ToList();

        return bestThird;
    }

    [Authorize]
    [HttpGet("knockout")]
    public async Task<IEnumerable<object>> GetKnockoutMatches()
    {
       
        using var conn = new NpgsqlConnection(_conn);

        var userId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;

        int? participantId = null;
        if (int.TryParse(userId, out var parsed))
        {
            participantId = parsed;
        }

        // ✅ Velg riktig seed-map
        var seedMap = participantId != null
            ? await _resolver.BuildSeedMapForUser(conn, participantId.Value)
            : await _resolver.BuildSeedMap(conn);

        var result = new List<object>();

        var matches = await conn.QueryAsync(@"
            SELECT *
            FROM match
            WHERE stage != 'GROUP'
            ORDER BY id;
        ");

        foreach (var m in matches)
        {
            string home = null;
            string away = null;

            // ✅ 1. bruk seedMap først (for bruker!)
            var homeSeed = (string?)m.homeseed;
            var awaySeed = (string?)m.awayseed;

            // ✅ bruk kun faktiske lag hvis vi er i GLOBAL (fasit)
            // ❗ viktig: IKKE for bruker
            if (participantId == null)
            {
                if (m.hometeamid != null)
                {
                    home = await conn.QueryFirstOrDefaultAsync<string>(
                        "SELECT name FROM team WHERE id = @id",
                        new { id = m.hometeamid });
                }

                if (m.awayteamid != null)
                {
                    away = await conn.QueryFirstOrDefaultAsync<string>(
                        "SELECT name FROM team WHERE id = @id",
                        new { id = m.awayteamid });
                }
            }

            // ✅ FALLBACK til seed (viktig for bruker-bracket!)
            if (home == null)
            {
                var seed = (string?)m.homeseed;

                if (!string.IsNullOrEmpty(seed) && seedMap.ContainsKey(seed))
                    home = seedMap[seed];
                else
                    home = seed; // fallback til "Winner 12" etc.
            }

            if (away == null)
            {
                var seed = (string?)m.awayseed;

                if (!string.IsNullOrEmpty(seed) && seedMap.ContainsKey(seed))
                    away = seedMap[seed];
                else
                    away = seed;
            }

            result.Add(new
            {
                m.id,
                home,
                away,
                homeseed = m.homeseed,   // ✅ NY!
                awayseed = m.awayseed,   // ✅ NY!
                m.stage,
                m.matchdate,

                // ✅ viktig for UI
                status = m.status,

                // ✅ scoring nivåer
                m.homescore_90,
                m.awayscore_90,
                m.homescore_et,
                m.awayscore_et,
                m.homescore_pen,
                m.awayscore_pen,

                // ✅ final score
                m.homescore,
                m.awayscore
            });
        }

        return result;
    }
    [Authorize(Roles = "Admin")]
    [HttpPut("{id}/score")]
    public async Task<IActionResult> UpdateScore(int id, [FromBody] UpdateScoreDto dto)
    {
        using var conn = new NpgsqlConnection(_conn);

        await conn.ExecuteAsync(@"
            UPDATE match
            SET 
                homescore_90 = @home90,
                awayscore_90 = @away90,
                homescore_et = @homeET,
                awayscore_et = @awayET,
                homescore_pen = @homePen,
                awayscore_pen = @awayPen,
                homescore = COALESCE(@homePen, @homeET, @home90),
                awayscore = COALESCE(@awayPen, @awayET, @away90),
                status = 'FINISHED'
            WHERE id = @id
        ", new {
            id,
            home90 = dto.HomeScore90,
            away90 = dto.AwayScore90,
            homeET = dto.HomeScoreET,
            awayET = dto.AwayScoreET,
            homePen = dto.HomeScorePen,
            awayPen = dto.AwayScorePen
        });

        var match = await conn.QueryFirstOrDefaultAsync(@"
            SELECT *
            FROM match
            WHERE id = @id
        ", new { id });
        
        if (match != null)
        {
            await _knockout.AdvanceWinner(match, 0);
        }
        return Ok();
    }
    [Authorize]
    [HttpGet("group/{groupName}/user")]
    public async Task<ActionResult<IEnumerable<GroupTableDto>>> GetUserGroupTable(string groupName)
    {
        using var conn = new NpgsqlConnection(_conn);

        var userId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;

        if (!int.TryParse(userId, out var participantId))
            return Unauthorized();

        var table = await _resolver.GetUserGroupTable(groupName, participantId, conn);
        var matches = await _resolver.GetUserGroupMatches(groupName, participantId, conn);

        var sorted = _resolver.SortUserTable(table, matches);

        return Ok(sorted);
    }
}
