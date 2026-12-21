using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace RotorMonitor.Api.Planning.Services;

public sealed record ExternalWorkOrderDetail(string WorkOrderNumber, int TargetQty, string Model);

public sealed class ExternalWorkOrderException(string message, Exception? innerException = null)
    : Exception(message, innerException);

public sealed class ExternalWorkOrderClient(
    HttpClient httpClient,
    ILogger<ExternalWorkOrderClient> logger)
{
    public async Task<ExternalWorkOrderDetail> GetDetailAsync(
        string workOrder,
        CancellationToken cancellationToken)
    {
        var requestUri =
            $"mes/tdc/get-mo-info?moNumber={Uri.EscapeDataString(workOrder)}&moType=0";

        HttpResponseMessage response;
        try
        {
            response = await httpClient.GetAsync(requestUri, cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            throw new ExternalWorkOrderException(
                $"Unable to retrieve work order '{workOrder}' from the upstream API.", exception);
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.NotFound)
                throw new ExternalWorkOrderException(
                    $"Work order '{workOrder}' was not found in the upstream API.");
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "Work order API returned status {StatusCode} for {WorkOrder}.",
                    (int)response.StatusCode,
                    workOrder);
                throw new ExternalWorkOrderException(
                    $"Work order API returned HTTP {(int)response.StatusCode} for '{workOrder}'.");
            }

            MesMoInfoResponse? payload;
            try
            {
                payload = await response.Content.ReadFromJsonAsync<MesMoInfoResponse>(
                    cancellationToken: cancellationToken);
            }
            catch (Exception exception) when (exception is System.Text.Json.JsonException or NotSupportedException)
            {
                throw new ExternalWorkOrderException(
                    $"Work order API returned invalid JSON for '{workOrder}'.", exception);
            }

            var description = payload?.Data?.Description;
            if (payload?.Success != true ||
                !string.Equals(payload.Data?.Result, "OK", StringComparison.OrdinalIgnoreCase) ||
                description is null)
                throw new ExternalWorkOrderException(
                    $"Work order API did not return a successful result for '{workOrder}'.");

            if (string.IsNullOrWhiteSpace(description.Mo) ||
                string.IsNullOrWhiteSpace(description.Model) ||
                !int.TryParse(description.TargetQty, out var targetQty) || targetQty < 1)
                throw new ExternalWorkOrderException(
                    "Work order API response must contain description.Mo, description.Model " +
                    "and a positive description['Target Qty'] value.");

            if (!string.Equals(description.Mo, workOrder, StringComparison.OrdinalIgnoreCase))
                throw new ExternalWorkOrderException(
                    $"Work order API returned Mo '{description.Mo}' for requested WO '{workOrder}'.");

            return new ExternalWorkOrderDetail(
                description.Mo.Trim(), targetQty, description.Model.Trim());
        }
    }

    private sealed record MesMoInfoResponse(
        [property: JsonPropertyName("success")] bool Success,
        [property: JsonPropertyName("data")] MesMoInfoData? Data);

    private sealed record MesMoInfoData(
        [property: JsonPropertyName("result")] string? Result,
        [property: JsonPropertyName("description")] MesMoDescription? Description);

    private sealed record MesMoDescription(
        [property: JsonPropertyName("Mo")] string? Mo,
        [property: JsonPropertyName("Target Qty")] string? TargetQty,
        [property: JsonPropertyName("Model")] string? Model);
}
