using System.Text.Json;

public class AnnexCProvider
{
    private readonly Dictionary<string, string[]> _mapping;

    public AnnexCProvider()
    {
        var json = File.ReadAllText("annexC.json");

        _mapping = JsonSerializer.Deserialize<Dictionary<string, string[]>>(json)
            ?? new Dictionary<string, string[]>();
    }

    public bool TryGetMapping(string key, out string[] mapping)
    {
        return _mapping.TryGetValue(key, out mapping);
    }
}
