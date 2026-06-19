using Microsoft.AspNetCore.Mvc;
using System.Text.Json;
using Dapper;
using Npgsql;

[ApiController]
[Route("api/import")]
public class ImportFixturesController : ControllerBase
{
    private readonly IConfiguration _config;

    public ImportFixturesController(IConfiguration config)
    {
        _config = config;
    }

    [HttpPost("fixtures")]
    public async Task<IActionResult> ImportFixtures()
    {
        await using var conn = new NpgsqlConnection(
            _config.GetConnectionString("DefaultConnection")
        );

        using var http = new HttpClient();

        // ✅ Hent flere dager (robust)
        var dates = new[]
        {
            DateTime.UtcNow.AddDays(-2),
            DateTime.UtcNow.AddDays(-1),
            DateTime.UtcNow,
            DateTime.UtcNow.AddDays(1)
        };

        foreach (var date in dates)
        {
            var dateStr = date.ToString("yyyy-MM-dd");

            var request = new HttpRequestMessage(
                HttpMethod.Get,
                $"https://v3.football.api-sports.io/fixtures?date={dateStr}"
            );

            request.Headers.Add("x-apisports-key", _config["FootballApi:ApiKey"]);

            var response = await http.SendAsync(request);

            if (!response.IsSuccessStatusCode)
            {
                Console.WriteLine($"❌ API error for {dateStr}");
                continue;
            }

            var json = await response.Content.ReadAsStringAsync();
            var doc = JsonDocument.Parse(json);

            var fixtures = doc.RootElement.GetProperty("response");

            Console.WriteLine($"\n--- {dateStr} ---");
            Console.WriteLine($"TOTAL FIXTURES: {fixtures.GetArrayLength()}");

            foreach (var f in fixtures.EnumerateArray())
            {
                var fixture = f.GetProperty("fixture");
                var teams = f.GetProperty("teams");
                var goals = f.GetProperty("goals");

                // ✅ CRITICAL: fixtureId
                var fixtureId = fixture.GetProperty("id").GetInt32();

                var homeApiId = teams.GetProperty("home").GetProperty("id").GetInt32();
                var awayApiId = teams.GetProperty("away").GetProperty("id").GetInt32();

                var homeName = teams.GetProperty("home").GetProperty("name").GetString();
                var awayName = teams.GetProperty("away").GetProperty("name").GetString();

                var statusShort = fixture.GetProperty("status")
                                         .GetProperty("short")
                                         .GetString();

                var status = statusShort switch
                {
                    "NS" => "NOT_STARTED",
                    "LIVE" => "LIVE",
                    "FT" => "FINISHED",
                    "AET" => "FINISHED",
                    "PEN" => "FINISHED",
                    _ => "NOT_STARTED"
                };

                var homeGoals = goals.GetProperty("home").ValueKind == JsonValueKind.Null
                    ? (int?)null
                    : goals.GetProperty("home").GetInt32();

                var awayGoals = goals.GetProperty("away").ValueKind == JsonValueKind.Null
                    ? (int?)null
                    : goals.GetProperty("away").GetInt32();

                Console.WriteLine($"⚽ {homeName} vs {awayName}");
                Console.WriteLine($"FixtureId: {fixtureId}");
                Console.WriteLine($"Score: {homeGoals}-{awayGoals} | {status}");

                // ✅ OPPDATERT QUERY (inkluderer api_fixture_id)
                var rows = await conn.ExecuteAsync(@"
                    UPDATE match
                    SET homescore = @homeGoals,
                        awayscore = @awayGoals,
                        status = @status,
                        api_fixture_id = @fixtureId
                    WHERE hometeamid = (
                        SELECT id FROM team WHERE api_id = @homeApiId
                    )
                    AND awayteamid = (
                        SELECT id FROM team WHERE api_id = @awayApiId
                    )
                ", new
                {
                    homeGoals,
                    awayGoals,
                    status,
                    homeApiId,
                    awayApiId,
                    fixtureId
                });

                Console.WriteLine($"✅ UPDATED ROWS: {rows}");
            }
        }

        return Ok("✅ Fixtures imported");
    }
}
