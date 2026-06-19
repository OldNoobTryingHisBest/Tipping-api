using Microsoft.AspNetCore.Mvc;
using Npgsql;
using Dapper;
using TippingApp.Api.Models;

[ApiController]
[Route("api/[controller]")]
public class ParticipantController : ControllerBase
{
    private readonly string _conn;

    public ParticipantController(IConfiguration config)
    {
      _conn = config.GetConnectionString("DefaultConnection");

        if (string.IsNullOrEmpty(_conn))
        {
            throw new Exception("Connection string mangler i appsettings.json");
        }
    }

    // ✅ GET - hent alle spillere
    [HttpGet]
    public async Task<IEnumerable<object>> Get()
    {
        using var conn = new NpgsqlConnection(_conn);

        var sql = "SELECT id, name FROM Participant ORDER BY id;";
        return await conn.QueryAsync(sql);
    }

    // ✅ POST - opprett ny spiller (ingen duplikater)
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateParticipantDto data)
    {
        // ✅ valider input
        if (string.IsNullOrWhiteSpace(data.Name))
        {
            return BadRequest(new { message = "Name is required" });
        }

        using var conn = new NpgsqlConnection(_conn);

        var sql = @"
            INSERT INTO Participant (Name)
            VALUES (@Name)
            RETURNING id;
        ";

        try
        {
            // ✅ lagre spiller
            var id = await conn.ExecuteScalarAsync<int>(sql, data);

            return Ok(new
            {
                id,
                name = data.Name
            });
        }
        catch (PostgresException ex) when (ex.SqlState == "23505")
        {
            // ✅ håndter duplicate (UNIQUE constraint)
            return Conflict(new
            {
                message = "Player already exists"
            });
        }
    }
}
