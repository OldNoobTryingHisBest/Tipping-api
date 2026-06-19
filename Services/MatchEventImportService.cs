using Dapper;
using Npgsql;
using System.Text;
using System.Text.RegularExpressions;

namespace TippingApp.Api.Services;

public class MatchEventImportService
{
    private readonly string _conn;

    public MatchEventImportService(IConfiguration config)
    {
        _conn = config.GetConnectionString("DefaultConnection")
            ?? throw new Exception("Missing DB connection string");
    }

    // ✅ Normalize string (VERY robust)
    private string Normalize(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return "";

        // lower + trim
        var normalized = input.ToLower().Trim();

        // fjern spesialtegn (punktum, bindestreker osv)
        normalized = Regex.Replace(normalized, @"[^\w\s]", "");

        // fjern doble spaces
        normalized = Regex.Replace(normalized, @"\s+", " ");

        return normalized;
    }

    // ✅ Last alle spillere én gang (cache klar)
    private async Task<List<dynamic>> GetPlayers(NpgsqlConnection conn)
    {
        return (await conn.QueryAsync(@"
            SELECT id, api_name
            FROM players
            WHERE api_name IS NOT NULL
        ")).ToList();
    }

    // ✅ Map API → PlayerId
    private int? MapPlayer(string? apiName, List<dynamic> players)
    {
        if (string.IsNullOrWhiteSpace(apiName))
            return null;

        var normalizedInput = Normalize(apiName);

        foreach (var p in players)
        {
            string dbName = Normalize(p.api_name?.ToString());

            // ✅ exact match
            if (dbName == normalizedInput)
                return (int)p.id;

            // ✅ fallback: "kylian mbappe" contains "mbappe"
            if (!string.IsNullOrEmpty(dbName) && normalizedInput.Contains(dbName))
                return (int)p.id;
        }

        return null;
    }

    // ✅ Normalize event types (single truth)
    private string NormalizeEventType(string? type)
    {
        if (string.IsNullOrWhiteSpace(type))
            return "UNKNOWN";

        var t = type.Trim().ToUpper();

        return t switch
        {
            "GOAL" => "GOAL",
            "SCORE" => "GOAL",
            "PENALTY_GOAL" => "GOAL",

            "OWN_GOAL" => "OWN_GOAL",

            "YELLOW" => "YELLOW",
            "YELLOW_CARD" => "YELLOW",

            "RED" => "RED",
            "RED_CARD" => "RED",

            "ASSIST" => "ASSIST",

            _ => "UNKNOWN"
        };
    }

    // ✅ MAIN METHOD (det eneste du trenger å kalle)
    public async Task ImportEvents(
        int matchId,
        List<dynamic> apiEvents)
    {
        if (apiEvents == null || !apiEvents.Any())
            return;

        using var conn = new NpgsqlConnection(_conn);

        var players = await GetPlayers(conn);

        var eventsToInsert = new List<dynamic>();

        foreach (var ev in apiEvents)
        {
            try
            {
                if (ev == null)
                    continue;

                string type = NormalizeEventType(ev.type?.ToString());
                string playerName = ev.player?.ToString() ?? "";

                int? playerId = MapPlayer(playerName, players);

                if (playerId == null)
                {
                    Console.WriteLine($"❌ Player not found: {playerName}");
                    continue;
                }

                // ✅ skip ukjente events (optional)
                if (type == "UNKNOWN")
                    continue;

                eventsToInsert.Add(new
                {
                    match_id = matchId,
                    player_id = playerId,
                    type
                });
            }
            catch (Exception ex)
            {
                Console.WriteLine($"❌ Error parsing event: {ex.Message}");
            }
        }

        if (!eventsToInsert.Any())
            return;

        // ✅ batch insert (effektiv)
        await conn.ExecuteAsync(@"
            INSERT INTO match_events (match_id, player_id, type)
            VALUES (@match_id, @player_id, @type)
        ", eventsToInsert);

        Console.WriteLine($"✅ Imported {eventsToInsert.Count} events for match {matchId}");
    }
}