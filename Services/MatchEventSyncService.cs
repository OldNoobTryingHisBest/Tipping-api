using Dapper;
using Microsoft.Extensions.Hosting;
using Npgsql;
using System.Text.Json;

namespace TippingApp.Api.Services;

public class MatchEventSyncService : BackgroundService
{
    private readonly IConfiguration _config;

    public MatchEventSyncService(IConfiguration config)
    {
        _config = config;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Console.WriteLine("⚽ MatchEventSyncService started");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var delay = await SyncEvents();

                Console.WriteLine($"⏳ Next sync in {delay.TotalMinutes} min\n");
                await Task.Delay(delay, stoppingToken);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"❌ Event sync error: {ex.Message}");
                await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
            }
        }
    }

    // ✅ DENNE MÅ VÆRE INNE I KLASSEN
    private async Task<TimeSpan> SyncEvents()
    {
        await using var conn = new NpgsqlConnection(
            _config.GetConnectionString("DefaultConnection")
        );

        using var http = new HttpClient();
        http.DefaultRequestHeaders.Add("x-apisports-key", _config["FootballApi:ApiKey"]);

        var matches = (await conn.QueryAsync<dynamic>(@"
            SELECT
                m.id,
                m.api_fixture_id,
                m.status,
                m.matchdate,
                m.last_event_sync
            FROM match m
            WHERE m.api_fixture_id IS NOT NULL
            AND m.matchdate >= NOW() - interval '10 hours'
        ")).ToList();

        if (matches.Count == 0)
            return TimeSpan.FromHours(1);

        Console.WriteLine($"📊 Processing {matches.Count} matches");

        foreach (var m in matches)
        {
            try
            {
                int matchId = m.id;
                int fixtureId = m.api_fixture_id;

                string url = $"https://v3.football.api-sports.io/fixtures/events?fixture={fixtureId}";
                var res = await http.GetAsync(url);

                if (!res.IsSuccessStatusCode)
                    continue;

                var json = await res.Content.ReadAsStringAsync();
                var doc = JsonDocument.Parse(json);

                if (!doc.RootElement.TryGetProperty("response", out var events))
                    continue;
                // ✅ Slette gamle eventer før import av nye
                await conn.ExecuteAsync(@"
                    DELETE FROM match_events
                    WHERE match_id = @matchId
                ", new { matchId });

                // ✅ DEDUPE STRUCTURES
                var uniqueEvents = new List<JsonElement>();
                var seen = new HashSet<string>();

                // ✅ FASE 1: DEDUPE FRA API
                foreach (var e in events.EnumerateArray())
                {
                    try
                    {
                        int minute = 0;
                        if (e.TryGetProperty("time", out var timeEl) &&
                            timeEl.TryGetProperty("elapsed", out var minEl))
                        {
                            minute = minEl.GetInt32();
                        }

                        string playerName = "";
                        if (e.TryGetProperty("player", out var playerEl) &&
                            playerEl.ValueKind != JsonValueKind.Null)
                        {
                            if (playerEl.TryGetProperty("name", out var nameEl))
                                playerName = nameEl.GetString() ?? "";
                        }

                        string type = e.GetProperty("type").GetString() ?? "";
                        string team = e.GetProperty("team").GetProperty("name").GetString() ?? "";

                        var normalizedName = playerName.ToLower().Replace(".", "").Trim();

                        var normalizedTeam = team.ToLower().Trim();
                        string detail = "";
                        if (e.TryGetProperty("detail", out var detailEl2))
                        {
                            detail = detailEl2.GetString() ?? "";
                        }

                        var dedupeKey = $"{type}-{detail}-{normalizedTeam}-{normalizedName}-{minute}";

                        if (seen.Contains(dedupeKey))
                            continue;

                        seen.Add(dedupeKey);
                        uniqueEvents.Add(e);
                    }
                    catch { }
                }

                // ✅ FASE 2: INSERT TIL DB
                foreach (var e in uniqueEvents)
                {
                    try
                    {
                        int minute = 0;
                        if (e.TryGetProperty("time", out var timeEl) &&
                            timeEl.TryGetProperty("elapsed", out var minEl))
                        {
                            minute = minEl.GetInt32();
                        }

                        string playerName = "";
                        int? playerApiId = null;

                        if (e.TryGetProperty("player", out var playerEl) &&
                            playerEl.ValueKind != JsonValueKind.Null)
                        {
                            if (playerEl.TryGetProperty("name", out var nameEl))
                                playerName = nameEl.GetString() ?? "";

                            if (playerEl.TryGetProperty("id", out var playerIdEl))
                                playerApiId = playerIdEl.GetInt32();
                        }

                        string teamName = "";
                        int? teamApiId = null;

                        if (e.TryGetProperty("team", out var teamEl) &&
                            teamEl.ValueKind != JsonValueKind.Null)
                        {
                            if (teamEl.TryGetProperty("name", out var tName))
                                teamName = tName.GetString() ?? "";

                            if (teamEl.TryGetProperty("id", out var tId))
                                teamApiId = tId.GetInt32();
                        }

                        string type = e.GetProperty("type").GetString() ?? "";

                        // ✅ NYTT – DETTE MANGLER DU
                        string detail = "";
                        if (e.TryGetProperty("detail", out var detailEl))
                        {
                            detail = detailEl.GetString() ?? "";
                        }

                        //if (playerApiId == null)
                        //    continue;
                        
                        // ✅ tillat events uten player
                        // (men behold fallback)
                        int playerIdToStore = playerApiId ?? 0;

                        var normalizedName = playerName.ToLower().Replace(".", "").Trim();                        
                        var safeName = string.IsNullOrWhiteSpace(normalizedName)
                            ? "team"
                            : normalizedName;
                        var key = $"{fixtureId}-{type}-{safeName}-{minute}";

                        await conn.ExecuteAsync(@"
                            INSERT INTO match_events (
                                match_id,
                                player_id,
                                player_name,
                                team,
                                team_api_id,
                                type,
                                minute,
                                detail,
                                api_event_key
                            )
                            VALUES (
                                @matchId,
                                @playerIdToStore,
                                @playerName,
                                @teamName,
                                @teamApiId,
                                @type,
                                @minute,
                                @detail,
                                @key
                            )
                            ON CONFLICT (api_event_key)
                            DO UPDATE SET
                                minute = EXCLUDED.minute;
                        ", new
                        {
                            matchId,
                            playerIdToStore,
                            playerName,
                            teamName,
                            teamApiId,
                            type,
                            minute,
                            detail,
                            key
                        });
                    }
                    catch (Exception ex){ Console.WriteLine($"❌ Insert error: {ex.Message}");}
                }
        await conn.ExecuteAsync(@"
            UPDATE match SET last_event_sync = NOW()
            WHERE id = @matchId
        ", new { matchId });
        }
        catch (Exception ex)
        {
            Console.WriteLine($"❌ Match error: {ex.Message}");
        }
        }

        Console.WriteLine("✅ Sync cycle done");

        var hasLive = matches.Any(m => m.status == "LIVE");

        // hent neste kamp
        var nextMatch = matches
            .Where(m => m.status == "NOT_STARTED")
            .OrderBy(m => m.matchdate)
            .FirstOrDefault();

        if (hasLive)
        {
            Console.WriteLine("⚡ Live kamp – poller hvert 2. minutt");
            return TimeSpan.FromMinutes(2);
        }

        if (nextMatch != null)
        {
            var timeToNext = (DateTime)nextMatch.matchdate - DateTime.UtcNow;

            if (timeToNext < TimeSpan.FromHours(1))
            {
                Console.WriteLine("⏳ Kamp snart – poller hvert 10. minutt");
                return TimeSpan.FromMinutes(10);
            }
        }

        Console.WriteLine("🌙 Ingen aktivitet – poller sjelden");
        return TimeSpan.FromMinutes(60);

    }
}
