using Microsoft.AspNetCore.Mvc;
using System.Text.Json;
using Dapper;
using Npgsql;

[ApiController]
[Route("api/import")]
public class ImportEventsController : ControllerBase
{
    private readonly IConfiguration _config;

    public ImportEventsController(IConfiguration config)
    {
        _config = config;
    }

    [HttpPost("events/{fixtureId}")]
    public async Task<IActionResult> ImportEvents(int fixtureId)
    {
        await using var conn = new NpgsqlConnection(
            _config.GetConnectionString("DefaultConnection")
        );

        using var http = new HttpClient();

        Console.WriteLine($"🔄 Fetching events for fixture {fixtureId}");

        var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"https://v3.football.api-sports.io/fixtures/events?fixture={fixtureId}"
        );

        request.Headers.Add("x-apisports-key", _config["FootballApi:ApiKey"]);

        var response = await http.SendAsync(request);

        if (!response.IsSuccessStatusCode)
        {
            Console.WriteLine("❌ API error");
            return StatusCode(500, "API error");
        }

        var json = await response.Content.ReadAsStringAsync();
        var doc = JsonDocument.Parse(json);

        var events = doc.RootElement.GetProperty("response");

        Console.WriteLine($"✅ EVENTS FOUND: {events.GetArrayLength()}");

        foreach (var e in events.EnumerateArray())
        {
            var time = e.GetProperty("time");
            var team = e.GetProperty("team");
            var player = e.GetProperty("player");

            var minute = time.GetProperty("elapsed").GetInt32();

            int? extraTime = null;
            if (time.TryGetProperty("extra", out var extraProp) &&
                extraProp.ValueKind != JsonValueKind.Null)
            {
                extraTime = extraProp.GetInt32();
            }

            var teamName = team.GetProperty("name").GetString();
            var teamApiId = team.GetProperty("id").GetInt32();

            var playerId = player.TryGetProperty("id", out var pid) &&
                           pid.ValueKind != JsonValueKind.Null
                ? pid.GetInt32()
                : (int?)null;

            var playerName = player.GetProperty("name").GetString();

            var type = e.GetProperty("type").GetString();
            var detail = e.GetProperty("detail").GetString();

            var comments = e.TryGetProperty("comments", out var c) &&
                           c.ValueKind != JsonValueKind.Null
                ? c.GetString()
                : null;

            // ✅ unik key for å unngå duplicates
            var apiEventKey = $"{fixtureId}-{minute}-{playerName}-{type}-{detail}";

            Console.WriteLine($"⚽ {minute}' {type} - {playerName}");

            var rows = await conn.ExecuteAsync(@"
                INSERT INTO match_events 
                (match_id, player_id, player_name, team, team_api_id, type, minute, extra_time, detail, api_event_key)
                SELECT 
                    m.id,
                    @playerId,
                    @playerName,
                    @teamName,
                    @teamApiId,
                    @type,
                    @minute,
                    @extraTime,
                    CAST(@detailJson AS jsonb),
                    @apiEventKey
                FROM match m
                WHERE m.api_fixture_id = @fixtureId
                AND NOT EXISTS (
                    SELECT 1 
                    FROM match_events me 
                    WHERE me.api_event_key = @apiEventKey
                )
            ", new
            {
                playerId,
                playerName,
                teamName,
                teamApiId,
                type,
                minute,
                extraTime,
                detailJson = JsonSerializer.Serialize(new
                {
                    detail,
                    comments
                }),
                apiEventKey,
                fixtureId
            });

            Console.WriteLine($"✅ Inserted: {rows}");
        }

        return Ok("✅ Events imported");
    }
}