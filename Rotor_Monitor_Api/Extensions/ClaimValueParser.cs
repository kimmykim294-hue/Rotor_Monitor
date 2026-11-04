using System.Text.Json;

namespace RotorMonitor.Api.Extensions;

internal static class ClaimValueParser
{
    public static IEnumerable<string> Split(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) yield break;
        var trimmed = value.Trim();
        if (trimmed.StartsWith('['))
        {
            string[]? values;
            try { values = JsonSerializer.Deserialize<string[]>(trimmed); }
            catch (JsonException) { yield break; }
            foreach (var item in values ?? [])
                if (!string.IsNullOrWhiteSpace(item)) yield return item.Trim();
            yield break;
        }
        foreach (var item in trimmed.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            yield return item.Trim('"', '\'');
    }
}
