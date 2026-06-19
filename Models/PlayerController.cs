using Microsoft.AspNetCore.Mvc;
using Npgsql;
using Dapper;

[ApiController]
[Route("api/[controller]")]
public class PlayersController : ControllerBase
{
    private readonly string _conn;

    public PlayersController(IConfiguration config)
    {
        _conn = config.GetConnectionString("DefaultConnection");
    }

    [HttpGet]
    public async Task<IActionResult> Get()
    {
        await using var conn = new NpgsqlConnection(_conn);

        var players = await conn.QueryAsync(@"
            SELECT 
                id,
                name,
                team_id AS teamId,
                position,
                jersey_number AS jerseyNumber
            FROM players
            ORDER BY name
        ");

        return Ok(players);
    }
}