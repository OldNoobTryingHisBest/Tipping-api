using Microsoft.AspNetCore.Mvc;
using Npgsql;
using Dapper;

[ApiController]
[Route("api/[controller]")]
public class LeaderboardController : ControllerBase
{
    private readonly string _conn;

    public LeaderboardController(IConfiguration config)
    {
        _conn = config.GetConnectionString("DefaultConnection");

        if (string.IsNullOrEmpty(_conn))
            throw new Exception("❌ Connection string mangler");
    }

    [HttpGet]
    public async Task<IEnumerable<object>> Get()
    {
        using var conn = new NpgsqlConnection(_conn);

        var data = await conn.QueryAsync(@"
            WITH current AS (
                SELECT 
                    p.id,
                    p.name,

                    COALESCE(SUM(mp.points), 0) AS matchpoints,

                    COALESCE(p.tablepoints, 0) AS tablepoints,
                    COALESCE(p.knockoutpoints, 0) AS knockoutpoints,
                    COALESCE(p.tournamentpoints, 0) AS tournamentpoints

                FROM participant p
                LEFT JOIN matchprediction mp ON mp.participantid = p.id

                GROUP BY 
                    p.id, 
                    p.name,
                    p.tablepoints,
                    p.knockoutpoints,
                    p.tournamentpoints
            ),

            ranked AS (
                SELECT *,
                    (matchpoints + tablepoints + knockoutpoints + tournamentpoints) AS totalpoints,
                    RANK() OVER (
                        ORDER BY 
                        (matchpoints + tablepoints + knockoutpoints + tournamentpoints) DESC
                    ) AS current_rank
                FROM current
            ),

            previous_snapshot AS (
                SELECT *
                FROM (
                    SELECT
                        participant_id,
                        total_points,
                        rank,
                        ROW_NUMBER() OVER (
                            PARTITION BY participant_id
                            ORDER BY created_at DESC
                        ) as rn
                    FROM leaderboard_snapshot
                ) x
                WHERE rn = 2
            )

            SELECT 
                r.id,
                r.name,

                r.matchpoints,
                r.tablepoints,
                r.knockoutpoints,
                r.tournamentpoints,

                r.totalpoints,

                (r.totalpoints - COALESCE(ps.total_points, r.totalpoints)) AS pointsdelta,
                COALESCE(ps.rank, r.current_rank) AS previous_rank,
                r.current_rank

            FROM ranked r
            LEFT JOIN previous_snapshot ps ON ps.participant_id = r.id


            ORDER BY r.totalpoints DESC;
        ");

        return data;
    }

    [HttpGet("history")]
    public async Task<IEnumerable<object>> GetHistory()
    {
        using var conn = new NpgsqlConnection(_conn);

        var data = await conn.QueryAsync(@"
            SELECT
                ls.match_id,
                ls.participant_id,
                p.name,
                ls.total_points,
                ls.rank,
                ls.created_at
            FROM leaderboard_snapshot ls
            JOIN participant p ON p.id = ls.participant_id
            ORDER BY ls.created_at
        ");

        return data;
    }

    [HttpPost("backfill-daily")]
    public async Task<IActionResult> BackfillDailySnapshots()
    {
        using var conn = new NpgsqlConnection(_conn);

        Console.WriteLine("🚀 Backfill DAILY snapshots...");

        // ✅ 1. slett gamle snapshots
        await conn.ExecuteAsync("TRUNCATE TABLE leaderboard_snapshot");

        // ✅ 2. hent dager med ferdige kamper
        var days = (await conn.QueryAsync<DateTime>(@"
            SELECT DISTINCT DATE(matchdate)
            FROM match
            WHERE status = 'FINISHED'
            ORDER BY DATE(matchdate)
        ")).ToList();

        Console.WriteLine($"📅 Fant {days.Count} dager");

        foreach (var day in days)
        {
            Console.WriteLine($"📸 Snapshot for {day:yyyy-MM-dd}");

            await conn.ExecuteAsync(@"
                INSERT INTO leaderboard_snapshot (
                    match_id,
                    participant_id,
                    total_points,
                    rank,
                    created_at
                )
                SELECT
                    0, -- valgfritt (ikke viktig lenger)
                    p.id,

                    (
                        COALESCE(SUM(mp.points), 0)
                        + COALESCE(p.tablepoints, 0)
                        + COALESCE(p.knockoutpoints, 0)
                        + COALESCE(p.tournamentpoints, 0)
                    ) AS total_points,

                    RANK() OVER (
                        ORDER BY
                        (
                            COALESCE(SUM(mp.points), 0)
                            + COALESCE(p.tablepoints, 0)
                            + COALESCE(p.knockoutpoints, 0)
                            + COALESCE(p.tournamentpoints, 0)
                        ) DESC
                    ),

                    @day

                FROM participant p

                LEFT JOIN matchprediction mp 
                    ON mp.participantid = p.id
                    AND mp.matchid IN (
                        SELECT id FROM match 
                        WHERE matchdate <= @day
                    )

                GROUP BY 
                    p.id,
                    p.tablepoints,
                    p.knockoutpoints,
                    p.tournamentpoints
            ", new { day });
        }

        Console.WriteLine("✅ DAILY backfill done!");

        return Ok("Daily snapshots created ✅");
    }

}