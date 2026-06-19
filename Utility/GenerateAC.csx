using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

var lines = File.ReadAllLines("annex_raw.txt");

var dict = new Dictionary<string, string[]>();

foreach (var line in lines)
{
    if (string.IsNullOrWhiteSpace(line)) continue;

    var parts = line.Split('\t', StringSplitOptions.RemoveEmptyEntries);

    // format:
    // [index] [groups] [3E] [3J] ...
    var groups = parts[1];
    var values = parts.Skip(2).Take(8);

    var key = string.Join(",", groups.ToCharArray());

    var mapped = values
        .Select(v => v.Replace("3", "").Trim())
        .ToArray();

    dict[key] = mapped;
}

var json = JsonSerializer.Serialize(dict, new JsonSerializerOptions
{
    WriteIndented = true
});

File.WriteAllText("annexC.json", json);