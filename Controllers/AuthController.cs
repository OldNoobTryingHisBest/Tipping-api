using Microsoft.AspNetCore.Mvc;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Dapper;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using BCrypt.Net;
using TippingApp.Api.Models;

[ApiController]
[Route("api/auth")]
public class AuthController : ControllerBase
{
    private readonly IConfiguration _config;
    private readonly string _conn;

    public AuthController(IConfiguration config)
    {
        _config = config;
        _conn = config.GetConnectionString("DefaultConnection")
            ?? throw new Exception("Connection string mangler!");
    }

    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] LoginRequest request)
    {
        using var conn = new NpgsqlConnection(_conn);

        // ✅ hent bruker fra DB
        var user = await conn.QueryFirstOrDefaultAsync<User>(@"
            SELECT id, name, passwordhash, isadmin 
            FROM users 
            WHERE LOWER(name) = LOWER(@name)
        ", new { name = request.Username });

        if (user == null)
        {
            Console.WriteLine($"❌ Login fail: user not found ({request.Username})");
            return Unauthorized("Feil brukernavn eller passord");
        }

        if (user.PasswordHash == null)
        {
            return BadRequest("SET_PASSWORD_REQUIRED");
        }

        // ✅ sjekk passord (hash)
        if (!BCrypt.Net.BCrypt.Verify(request.Password, user.PasswordHash))
        {
            Console.WriteLine($"❌ Login fail: wrong password ({request.Username})");
            return Unauthorized("Feil brukernavn eller passord");
        }

        // ✅ generer JWT
        var token = GenerateJwtToken(user);

        Console.WriteLine($"✅ Login OK: {user.Name}");

        return Ok(new
        {
            token,
            participantId = user.Id,
            isAdmin = user.IsAdmin,
            name = user.Name
        });
    }

    [HttpPost("set-password")]
    public async Task<IActionResult> SetPassword([FromBody] LoginRequest request)
    {
        using var conn = new NpgsqlConnection(_conn);

        var user = await conn.QueryFirstOrDefaultAsync<User>(@"
            SELECT * FROM users WHERE LOWER(name) = LOWER(@name)
        ", new { name = request.Username });

        if (user == null)
            return NotFound();

        var hash = BCrypt.Net.BCrypt.HashPassword(request.Password);

        await conn.ExecuteAsync(@"
            UPDATE users
            SET passwordhash = @hash
            WHERE id = @id
        ", new { hash, id = user.Id });

        return Ok();
    }

    private string GenerateJwtToken(User user)
    {
        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Name, user.Name),
            new Claim(ClaimTypes.Role, user.IsAdmin ? "Admin" : "User")
        };

        var key = new SymmetricSecurityKey(
            Encoding.UTF8.GetBytes(_config["Jwt:Key"])
        );

        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: _config["Jwt:Issuer"],
            audience: _config["Jwt:Audience"],
            claims: claims,
            expires: DateTime.UtcNow.AddHours(12),
            signingCredentials: creds
        );

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
 
    public class LoginRequest
    {
        public string Username { get; set; } = "";
        public string Password { get; set; } = "";
    }

}