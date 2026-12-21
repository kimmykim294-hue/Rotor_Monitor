using System.Security.Cryptography;
using System.Text;

namespace RotorMonitor.Api.Planning.Services;

public static class PlanningRevisionFingerprint
{
    public static byte[] Create(long sourceScheduleId, DateTimeOffset dpsStartDate,
        string? routeCode, string? model, string? lineCode)
    {
        var canonical = string.Join('\u001f',
            sourceScheduleId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            DatabaseTicks(dpsStartDate).ToString(System.Globalization.CultureInfo.InvariantCulture),
            Normalize(routeCode), Normalize(model), Normalize(lineCode));
        return SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
    }

    public static byte[] Create(PlanningScheduleSource source) => Create(source.SourceScheduleId,
        source.DpsStartDate, source.RouteCode, source.Model, source.LineCode);

    public static byte[] Create(Domain.PlanningSchedule schedule) => Create(schedule.SourceScheduleId,
        schedule.DpsStartDate, schedule.RouteCode, schedule.Model, schedule.LineCode);

    private static string Normalize(string? value) => value?.Trim().ToUpperInvariant() ?? "";
    private static long DatabaseTicks(DateTimeOffset value) => value.UtcTicks / 10;
}
