using System.Text.Json;

namespace TippingApp.Api.Services;

public class ApiFootballService
{
    private readonly HttpClient _http;

    public ApiFootballService(IHttpClientFactory factory)
    {
        _http = factory.CreateClient("ApiFootball");
    }

    public async Task<JsonDocument> GetFixtures(int leagueId, int season, DateTime from, DateTime to)
    {
        var url = $"fixtures?league={leagueId}&season={season}&from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}";

        var response = await _http.GetAsync(url);
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadAsStringAsync();
        return JsonDocument.Parse(json);
    }
}
