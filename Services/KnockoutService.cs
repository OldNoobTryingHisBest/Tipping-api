using Dapper;
using Npgsql;

namespace TippingApp.Api.Services;

public class KnockoutService
{
    private readonly string _conn;
    private readonly SeedResolverService _resolver;

    public KnockoutService(IConfiguration config, SeedResolverService resolver)
    {
        _conn = config.GetConnectionString("DefaultConnection")
            ?? throw new Exception("Connection string mangler");

        _resolver = resolver;
    }

    public async Task AdvanceWinner(dynamic match, int participantId)
    {
        if ((string)match.stage == "GROUP")
            return;

        using var conn = new NpgsqlConnection(_conn);

        var seedMap = await _resolver.BuildSeedMap(conn);

        // ✅ HENT prediction for riktig bruker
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
        ", new { 
            matchId = (int)match.id,
            sourceMatchId = (int?)match.sourcematchid,
            participantId = participantId
        });

        // ✅ IGNORER tom prediction (viktig for brukere som ikke har tippet)
        bool hasValidPrediction =
            prediction != null &&
            prediction.predictedhomescore != null &&
            prediction.predictedawayscore != null;

        // ✅ resolve team names
        string? homeName = null;
        string? awayName = null;

        if (match.hometeamid != null)
        {
            homeName = await conn.QueryFirstOrDefaultAsync<string>(
                "SELECT name FROM team WHERE id = @id",
                new { id = match.hometeamid }
            );
        }
        else if (match.homeseed != null && seedMap.ContainsKey((string)match.homeseed))
        {
            homeName = seedMap[(string)match.homeseed];
        }

        if (match.awayteamid != null)
        {
            awayName = await conn.QueryFirstOrDefaultAsync<string>(
                "SELECT name FROM team WHERE id = @id",
                new { id = match.awayteamid }
            );
        }
        else if (match.awayseed != null && seedMap.ContainsKey((string)match.awayseed))
        {
            awayName = seedMap[(string)match.awayseed];
        }

        if (homeName == null || awayName == null)
            return;

        // ✅ SCORE (prediction vs fasit)
        int? h90;
        int? a90;
        int? hET;
        int? aET;
        int? hPen;
        int? aPen;

        if (participantId != 0 && hasValidPrediction)
        {
            h90 = (int?)prediction.predictedhomescore;
            a90 = (int?)prediction.predictedawayscore;

            hET = (int?)prediction.predictedhomescoreet;
            aET = (int?)prediction.predictedawayscoreet;

            hPen = (int?)prediction.predictedhomescorepen;
            aPen = (int?)prediction.predictedawayscorepen;
        }
        else
        {
            h90 = match.homescore_90;
            a90 = match.awayscore_90;

            hET = match.homescore_et;
            aET = match.awayscore_et;

            hPen = match.homescore_pen;
            aPen = match.awayscore_pen;
        }

        string? winnerName = null;
        string? loserName = null;

        // ✅ 90
        if (h90 > a90)
        {
            winnerName = homeName;
            loserName = awayName;
        }
        else if (h90 < a90)
        {
            winnerName = awayName;
            loserName = homeName;
        }
        else
        {
            // ✅ ET
            if (hET != null && aET != null)
            {
                if (hET > aET)
                {
                    winnerName = homeName;
                    loserName = awayName;
                }
                else if (hET < aET)
                {
                    winnerName = awayName;
                    loserName = homeName;
                }
                else
                {
                    // ✅ PEN
                    if (hPen != null && aPen != null)
                    {
                        if (hPen > aPen)
                        {
                            winnerName = homeName;
                            loserName = awayName;
                        }
                        else
                        {
                            winnerName = awayName;
                            loserName = homeName;
                        }
                    }
                }
            }
        }

        if (winnerName == null)
            return;

        var winnerId = await conn.QueryFirstOrDefaultAsync<int?>(
            "SELECT id FROM team WHERE name = @name",
            new { name = winnerName }
        );

        var baseId = match.sourcematchid ?? match.id;

        string winnerKey = $"Winner {baseId}";
        string loserKey = $"Loser {baseId}";

        // ✅ WINNER propagation
        var nextMatches = (await conn.QueryAsync(@"
            SELECT *
            FROM match
            WHERE homeseed = @winner OR awayseed = @winner
        ", new { winner = winnerKey })).ToList();

        foreach (var nextMatch in nextMatches)
        {
            if ((string?)nextMatch.homeseed == winnerKey)
            {
                await conn.ExecuteAsync(@"
                    UPDATE match SET hometeamid = @teamId WHERE id = @id
                ", new { teamId = winnerId, id = nextMatch.id });
            }

            if ((string?)nextMatch.awayseed == winnerKey)
            {
                await conn.ExecuteAsync(@"
                    UPDATE match SET awayteamid = @teamId WHERE id = @id
                ", new { teamId = winnerId, id = nextMatch.id });
            }
        }

        // ✅ LOSER propagation (for bronse osv.)
        var loserMatches = (await conn.QueryAsync(@"
            SELECT *
            FROM match
            WHERE homeseed = @loser OR awayseed = @loser
        ", new { loser = loserKey })).ToList();

        foreach (var nextMatch in loserMatches)
        {
            if ((string?)nextMatch.homeseed == loserKey)
            {
                await conn.ExecuteAsync(@"
                    UPDATE match SET hometeamid = @teamId WHERE id = @id
                ", new { teamId = winnerId, id = nextMatch.id });
            }

            if ((string?)nextMatch.awayseed == loserKey)
            {
                await conn.ExecuteAsync(@"
                    UPDATE match SET awayteamid = @teamId WHERE id = @id
                ", new { teamId = winnerId, id = nextMatch.id });
            }
        }
    }
}