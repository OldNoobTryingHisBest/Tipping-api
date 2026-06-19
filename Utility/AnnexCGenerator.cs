using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.IO;

namespace TippingApp.Api.Utility
{
    public class AnnexCGenerator
    {
        private static readonly string[] Groups =
        {
            "A","B","C","D","E","F","G","H","I","J","K","L"
        };

        public static void Generate()
        {
            var combinations = GetCombinations(Groups, 8);

            var result = new Dictionary<string, string[]>();

            foreach (var combo in combinations)
            {
                var key = string.Join(",", combo.OrderBy(g => g));

                var mapping = combo
                    .OrderBy(g => g)
                    .Reverse()
                    .ToArray();

                result[key] = mapping;
            }

            var json = JsonSerializer.Serialize(result, new JsonSerializerOptions
            {
                WriteIndented = true
            });

            File.WriteAllText("annexC.json", json);

            Console.WriteLine("✅ annexC.json generert");
        }

        private static IEnumerable<List<string>> GetCombinations(string[] arr, int k)
        {
            int n = arr.Length;
            var result = new List<List<string>>();

            int[] indices = Enumerable.Range(0, k).ToArray();

            while (true)
            {
                result.Add(indices.Select(i => arr[i]).ToList());

                int i;
                for (i = k - 1; i >= 0; i--)
                {
                    if (indices[i] != i + n - k)
                        break;
                }

                if (i < 0) break;

                indices[i]++;
                for (int j = i + 1; j < k; j++)
                {
                    indices[j] = indices[j - 1] + 1;
                }
            }

            return result;
        }
    }
}