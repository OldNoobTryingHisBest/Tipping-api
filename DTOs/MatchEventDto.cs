namespace TippingApp.Api.DTOs;

public class MatchEventDto
{
    public int Id { get; set; }
    public string Type { get; set; }
    public int Minute { get; set; }
    public string PlayerName { get; set; }
    public string Team { get; set; }
    public int? TeamId { get; set; }
    public string ApiEventKey { get; set; }

     public string Detail { get; set; } // ✅ MÅ HA DENNE
}
