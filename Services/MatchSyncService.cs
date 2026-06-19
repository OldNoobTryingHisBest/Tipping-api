using Dapper;
using Microsoft.Extensions.Hosting;
using Npgsql;
using System.Text.Json;

namespace TippingApp.Api.Services;

public class MatchSyncService : BackgroundService
{
    private readonly IConfiguration _config;

    public MatchSyncService(IConfiguration config)
    {
        _config = config;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Console.WriteLine("🚀 MatchSyncService started");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var delay = await SyncCycle();
                Console.WriteLine($"⏳ Next sync in {delay.TotalMinutes} min\n");
                await Task.Delay(delay, stoppingToken);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"❌ Sync error: {ex.Message}");
                await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
            }
        }
    }

    private async Task<TimeSpan> SyncCycle()
    {
        await using var conn = new NpgsqlConnection(
            _config.GetConnectionString("DefaultConnection")
        );

        using var http = new HttpClient();
        http.DefaultRequestHeaders.Add("x-apisports-key", _config["FootballApi:ApiKey"]);

        // ✅ ✅ ONLY ACTIVE MATCHES
        var matches = (await conn.QueryAsync<dynamic>(@"
            SELECT id, api_fixture_id, matchdate, status
            FROM match
            WHERE api_fixture_id IS NOT NULL
            AND matchdate >= NOW() - interval '10 hours'
        ")).ToList();

        if (!matches.Any())
        {
            Console.WriteLine("😴 No active matches");
            return TimeSpan.FromHours(1);
        }

        bool hasLive = false;

        foreach (var m in matches)
        {
            int fixtureId = m.api_fixture_id;
            int matchId = m.id;

            Console.WriteLine($"🔄 Syncing match {matchId} (fixture {fixtureId})");

            try
            {
                var res = await http.GetAsync(
                    $"https://v3.football.api-sports.io/fixtures?id={fixtureId}"
                );

                if (!res.IsSuccessStatusCode)
                    continue;

                var json = await res.Content.ReadAsStringAsync();
                var doc = JsonDocument.Parse(json);

                if (!doc.RootElement.TryGetProperty("response", out var responseArray)
                    || responseArray.GetArrayLength() == 0)
                    continue;

                var f = responseArray[0];

                var statusShort = f.GetProperty("fixture")
                                   .GetProperty("status")
                                   .GetProperty("short")
                                   .GetString();

                var status = statusShort switch
                {
                    "NS" => "NOT_STARTED",

                    // ✅ ALLE LIVE-varianter
                    "1H" => "LIVE",
                    "2H" => "LIVE",
                    "HT" => "LIVE",
                    "ET" => "LIVE",
                    "P" => "LIVE",
                    "LIVE" => "LIVE",

                    // ✅ Ferdig
                    "FT" => "FINISHED",
                    "AET" => "FINISHED",
                    "PEN" => "FINISHED",

                    _ => "LIVE" // fallback – bedre enn å miste kampen
                };

                var goals = f.GetProperty("goals");

                int? homeGoals = goals.GetProperty("home").ValueKind == JsonValueKind.Null
                    ? null
                    : goals.GetProperty("home").GetInt32();

                int? awayGoals = goals.GetProperty("away").ValueKind == JsonValueKind.Null
                    ? null
                    : goals.GetProperty("away").GetInt32();

                // ✅ 1. oppdater match
                await conn.ExecuteAsync(@"
                    UPDATE match
                    SET homescore = @homeGoals,
                        awayscore = @awayGoals,
                        status = @status
                    WHERE id = @matchId
                ", new { homeGoals, awayGoals, status, matchId });


                // ✅ HANDLE FINISHED MATCH
                if (status == "FINISHED")
                {
                    // ✅ 2. OPPDATER POINTS
                    await conn.ExecuteAsync(@"
                        UPDATE matchprediction mp
                        SET points =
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
                        FROM match m
                        WHERE mp.matchid = m.id
                        AND m.id = @matchId
                        AND m.points_calculated = FALSE
                    ", new { matchId });

                    // ✅ 3. marker som ferdig
                    await conn.ExecuteAsync(@"
                        UPDATE match
                        SET points_calculated = TRUE
                        WHERE id = @matchId
                    ", new { matchId });

                    // ✅ 4. SNAPSHOT (1 per dag)
                    var alreadySnapshotted = await conn.ExecuteScalarAsync<bool>(@"
                        SELECT EXISTS (
                            SELECT 1
                            FROM leaderboard_snapshot
                            WHERE created_at::date = CURRENT_DATE
                        )
                    ");

                    if (!alreadySnapshotted)
                    {
                        Console.WriteLine("📸 Creating DAILY snapshot");

                        await conn.ExecuteAsync(@"
                            INSERT INTO leaderboard_snapshot (
                                match_id,
                                participant_id,
                                total_points,
                                rank,
                                created_at
                            )
                            SELECT
                                @matchId,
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

                                NOW()

                            FROM participant p
                            LEFT JOIN matchprediction mp 
                                ON mp.participantid = p.id

                            GROUP BY 
                                p.id, 
                                p.tablepoints, 
                                p.knockoutpoints, 
                                p.tournamentpoints
                        ", new { matchId });
                    }
                }

                // ✅ LIVE CHECK SKAL UTENFOR
                if (status == "LIVE")
                    hasLive = true;

                await Task.Delay(500);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"❌ Match {matchId} failed: {ex.Message}");
            }
        }

        return hasLive
            ? TimeSpan.FromMinutes(2)
            : TimeSpan.FromMinutes(30);
    }
}