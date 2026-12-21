using Microsoft.Extensions.Options;
using RotorMonitor.Api.Options;

namespace RotorMonitor.Api.Production.Services;

public sealed class ShiftResolver(
    IOptions<ShiftScheduleOptions> options,
    IOptions<TimeOptions> timeOptions)
{
    private readonly ShiftScheduleOptions _schedule = options.Value;
    private readonly TimeZoneInfo _plantTimeZone =
        TimeZoneInfo.FindSystemTimeZoneById(timeOptions.Value.PlantTimeZoneId);

    public string Resolve(DateTimeOffset resultAt)
    {
        var plantTimestamp = TimeZoneInfo.ConvertTime(resultAt, _plantTimeZone);
        var localTime = TimeOnly.FromTimeSpan(plantTimestamp.TimeOfDay);
        if (localTime >= _schedule.DayStart && localTime < _schedule.DayEnd)
            return "DAY";

        if (localTime >= _schedule.NightStart || localTime < _schedule.NightEnd)
            return "NIGHT";

        return "UNASSIGNED";
    }
}
