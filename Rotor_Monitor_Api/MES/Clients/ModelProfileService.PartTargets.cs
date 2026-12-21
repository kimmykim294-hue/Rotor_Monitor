using RotorMonitor.Api.Production.Services;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.MES.Services;

public sealed partial class ModelProfileService
{
    internal const string MissingRecommendationPrefix = "MES returned no recommendation for part ";
    internal const string UnusableRecommendationPrefix = "MES did not return one usable requiredQty for part ";

    public async Task<object> PartTargetsAsync(string wo, IReadOnlyCollection<string> partNos, CancellationToken token,
        AuthenticationHeaderValue? authorization = null)
    {
        if (authorization is null)
        {
            var session = await sessions.GetLatestActiveAsync(token)
                ?? throw new ModelProfileException("Sign in to load part targets.", 409);
            authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        }
        wo = wo.Trim();
        var parts = partNos.Select(part => part.Trim()).Where(part => part.Length > 0).Distinct(StringComparer.Ordinal);
        using var client = clients.CreateClient("MesData");
        var targets = new Dictionary<string, int>();
        var missing = new List<string>();
        foreach (var part in parts)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"workorder/workorders/recommend/{Uri.EscapeDataString(part)}");
            request.Headers.Authorization = authorization;
            using var response = await client.SendAsync(request, token);
            if (!response.IsSuccessStatusCode)
                throw new ModelProfileException($"Work order recommendations returned HTTP {(int)response.StatusCode} for part {part}.", 502);

            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                throw new ModelProfileException($"Work order recommendations did not return an array for part {part}.", 502);
            var quantities = document.RootElement.EnumerateArray()
                .Where(row => row.ValueKind == JsonValueKind.Object &&
                    string.Equals(Text(row, "workOrderNo").Trim(), wo, StringComparison.OrdinalIgnoreCase))
                .Select(row => Int(row, "requiredQty"))
                .Distinct().ToArray();
            if (quantities.Length == 1 && quantities[0] is int quantity && quantity >= 0)
                targets.Add(part, quantity);
            else if (quantities.Length == 0)
                missing.Add($"{MissingRecommendationPrefix}{part} on WO {wo}.");
            else
                missing.Add($"{UnusableRecommendationPrefix}{part} on WO {wo}.");
        }
        if (targets.Count == 0 && missing.Count > 0)
            throw new ModelProfileException(string.Join(" ", missing), 422)
            { RecommendationTargetUnavailable = true };
        return targets;
    }
}
