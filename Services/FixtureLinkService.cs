using Dapper;
using Microsoft.Extensions.Hosting;
using Npgsql;
using System.Text.Json;
using System.Globalization;

namespace TippingApp.Api.Services;

public class FixtureLinkService : BackgroundService
{
    private readonly IConfiguration _config;

    public FixtureLinkService(IConfiguration config)
    {
        _config = config;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Console.WriteLine("🔗 FixtureLinkService v4 started");

        try
        {
            await LinkMissingFixtures();
            await RepairMissingDates();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"❌ Error: {ex.Message}");
        }

        Console.WriteLine("✅ FixtureLinkService v4 finished");
    }

    // ============================================
    // ✅ PART 1: LINK NEW MATCHES
    // ============================================
    private async Task LinkMissingFixtures()
    {
        await using var conn = new NpgsqlConnection(
            _config.GetConnectionString("DefaultConnection")
        );

        using var http = new HttpClient();
        http.DefaultRequestHeaders.Add("x-apisports-key", _config["FootballApi:ApiKey"]);

        var matches = (await conn.QueryAsync<dynamic>(@"
            SELECT 
                m.id,
                m.matchdate,
                t1.api_id as home_api_id,
                t2.api_id as away_api_id,
                t1.name as home_name,
                t2.name as away_name
            FROM match m
            JOIN team t1 ON t1.id = m.hometeamid
            JOIN team t2 ON t2.id = m.awayteamid
            WHERE m.api_fixture_id IS NULL
            ORDER BY m.matchdate
        ")).ToList();

        if (!matches.Any())
        {
            Console.WriteLine("✅ No matches need linking");
            return;
        }

        Console.WriteLine($"🔍 Missing fixtureId: {matches.Count}");

        var dates = matches
            .Where(m => ((DateTime)m.matchdate) <= DateTime.UtcNow.AddDays(3))
            .Select(m => ((DateTime)m.matchdate).Date)
            .Distinct()
            .OrderBy(d => d)
            .ToList();

        foreach (var date in dates)
        {
            var dateStr = date.ToString("yyyy-MM-dd");

            Console.WriteLine($"\n📅 Fetching fixtures for {dateStr}");

            var res = await http.GetAsync(
                $"https://v3.football.api-sports.io/fixtures?date={dateStr}"
            );

            if (!res.IsSuccessStatusCode)
            {
                Console.WriteLine("❌ API error");
                continue;
            }

            var json = await res.Content.ReadAsStringAsync();
            var doc = JsonDocument.Parse(json);

            var fixtures = doc.RootElement.GetProperty("response");

            Console.WriteLine($"Fixtures: {fixtures.GetArrayLength()}");

            foreach (var f in fixtures.EnumerateArray())
            {
                try
                {
                    var fixture = f.GetProperty("fixture");

                    var fixtureId = fixture.GetProperty("id").GetInt32();
                    var apiDateStr = fixture.GetProperty("date").GetString();

                    var apiDate = ParseDate(apiDateStr);

                    var teams = f.GetProperty("teams");

                    var homeApiId = teams.GetProperty("home").GetProperty("id").GetInt32();
                    var awayApiId = teams.GetProperty("away").GetProperty("id").GetInt32();

                    var match = matches.FirstOrDefault(m =>
                        m.home_api_id == homeApiId &&
                        m.away_api_id == awayApiId
                    );

                    if (match == null)
                        continue;

                    int matchId = match.id;
                    DateTime dbDate = match.matchdate;

                    if (apiDate != null)
                    {
                        var diff = Math.Abs((dbDate - apiDate.Value).TotalHours);

                        if (diff > 24)
                        {
                            Console.WriteLine($"⚠️ Skip mismatch ({diff:F1}h)");
                            continue;
                        }
                    }

                    Console.WriteLine($"✅ LINKED: {match.home_name} vs {match.away_name}");

                    await conn.ExecuteAsync(@"
                        UPDATE match
                        SET api_fixture_id = @fixtureId,
                            api_matchdate = @apiDate
                        WHERE id = @matchId
                    ", new { fixtureId, matchId, apiDate });

                    matches.Remove(match);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"❌ Error: {ex.Message}");
                }
            }

            await Task.Delay(500);
        }
    }

    // ============================================
    // ✅ PART 2: REPAIR api_matchdate
    // ============================================
    private async Task RepairMissingDates()
    {
        await using var conn = new NpgsqlConnection(
            _config.GetConnectionString("DefaultConnection")
        );

        using var http = new HttpClient();
        http.DefaultRequestHeaders.Add("x-apisports-key", _config["FootballApi:ApiKey"]);

        var matches = (await conn.QueryAsync<dynamic>(@"
            SELECT id, api_fixture_id
            FROM match
            WHERE api_fixture_id IS NOT NULL
            AND api_matchdate IS NULL
        ")).ToList();

        if (!matches.Any())
        {
            Console.WriteLine("✅ No matches need repair");
            return;
        }

        Console.WriteLine($"🛠 Repairing {matches.Count} matches");

        foreach (var m in matches)
        {
            try
            {
                int fixtureId = m.api_fixture_id;

                var res = await http.GetAsync(
                    $"https://v3.football.api-sports.io/fixtures?id={fixtureId}"
                );

                if (!res.IsSuccessStatusCode)
                {
                    Console.WriteLine($"❌ API error for {fixtureId}");
                    continue;
                }

                var json = await res.Content.ReadAsStringAsync();
                var doc = JsonDocument.Parse(json);

                var fixture = doc.RootElement
                                 .GetProperty("response")[0]
                                 .GetProperty("fixture");

                var apiDateStr = fixture.GetProperty("date").GetString();
                var apiDate = ParseDate(apiDateStr);

                Console.WriteLine($"✅ REPAIRED {fixtureId} → {apiDate}");

                await conn.ExecuteAsync(@"
                    UPDATE match
                    SET api_matchdate = @apiDate
                    WHERE id = @id
                ", new { apiDate, id = m.id });

                await Task.Delay(200);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"❌ Repair error: {ex.Message}");
            }
        }
    }

    // ============================================
    // ✅ HELPER
    // ============================================
    private DateTime? ParseDate(string? apiDateStr)
    {
        if (string.IsNullOrEmpty(apiDateStr))
            return null;

        return DateTime.Parse(
            apiDateStr,
            null,
            DateTimeStyles.RoundtripKind
        );
    }
}
