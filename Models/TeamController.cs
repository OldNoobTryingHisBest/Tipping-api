using Microsoft.AspNetCore.Mvc;
using Npgsql;
using Dapper;

[ApiController]
[Route("api/[controller]")]
public class TeamController : ControllerBase
{
    private readonly string _conn;

    public TeamController(IConfiguration config)
    {
        _conn = config.GetConnectionString("DefaultConnection");
    }

    [HttpGet]
    public async Task<IActionResult> Get()
    {
        await using var conn = new NpgsqlConnection(_conn);

        var teams = await conn.QueryAsync(@"
            SELECT id, name
            FROM team
            ORDER BY name
        ");

        return Ok(teams);
    }
}