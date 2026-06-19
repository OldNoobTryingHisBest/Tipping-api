//using TippingApp.Api.Utility;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using System.Text;
using TippingApp.Api.Services;
using System.Security.Claims;

var builder = WebApplication.CreateBuilder(args);

// ✅ Controllers
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer(); // ✅ LEGG TIL
builder.Services.AddSwaggerGen();           // ✅ LEGG TI


// ✅ Services
builder.Services.AddScoped<GroupStandingsService>();
builder.Services.AddScoped<AnnexCProvider>();
builder.Services.AddScoped<SeedResolverService>();
builder.Services.AddScoped<KnockoutService>();
builder.Services.AddScoped<ScoringService>();
builder.Services.AddHostedService<MatchSyncService>();
builder.Services.AddHostedService<FixtureLinkService>();
builder.Services.AddHostedService<MatchEventSyncService>();

builder.Services.AddHttpClient("ApiFootball", (sp, client) =>
{
    var config = sp.GetRequiredService<IConfiguration>();

    client.BaseAddress = new Uri(config["FootballApi:BaseUrl"]!);
    client.DefaultRequestHeaders.Add("x-apisports-key", config["FootballApi:ApiKey"]!);
    client.DefaultRequestHeaders.Add("Accept", "application/json");
});

builder.Services.AddScoped<ApiFootballService>();


// ✅ CORS (React)
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowFrontend", policy =>
    {
        policy
            .WithOrigins("http://localhost:5173")
            .AllowAnyHeader()
            .AllowAnyMethod();
    });
});

// ✅ ✅ JWT CONFIG (safe)
var jwtSettings = builder.Configuration.GetSection("Jwt");

var jwtKey = jwtSettings["Key"]
    ?? throw new Exception("JWT Key missing in configuration");

var jwtIssuer = jwtSettings["Issuer"]
    ?? throw new Exception("JWT Issuer missing in configuration");

var jwtAudience = jwtSettings["Audience"]
    ?? throw new Exception("JWT Audience missing in configuration");

builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
})
.AddJwtBearer(options =>
{
    options.SaveToken = true;

    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,

        ValidIssuer = jwtIssuer,
        ValidAudience = jwtAudience,

        IssuerSigningKey = new SymmetricSecurityKey(
            Encoding.UTF8.GetBytes(jwtKey)),

        RoleClaimType = ClaimTypes.Role,
        ClockSkew = TimeSpan.Zero
    };
});

builder.Services.AddAuthorization();

var app = builder.Build();

// ✅ Dev-only tools (kan utvides senere)
if (app.Environment.IsDevelopment())
{
    // f.eks swagger senere
    app.UseSwagger();
    app.UseSwaggerUI();
}

// ✅ CORS (må før auth!)
app.UseCors("AllowFrontend");

// ✅ Auth pipeline (riktig rekkefølge)
app.UseAuthentication();
app.UseAuthorization();

// ✅ Controllers
app.MapControllers();
//AnnexCGenerator.Generate();

app.Run();