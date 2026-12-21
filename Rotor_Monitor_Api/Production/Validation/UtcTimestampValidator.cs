namespace RotorMonitor.Api.Validation;

public static class UtcTimestampValidator
{
    public static bool IsUtc(DateTimeOffset value) => value.Offset == TimeSpan.Zero;
}
