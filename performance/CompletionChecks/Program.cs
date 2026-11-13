using RotorMonitor.Api.Domain;

var cases = new (string? Status, string? Message, bool Expected)[]
{
    ("ALARM", "Target Reached (Full)", true),
    ("ERROR", "Target Reached (Full)", true),
    ("ALARM", "FAIL:MO IS NOT INLINE OR CLOSED", true),
    ("ERROR", "MO IS NOT INLINE OR CLOSED", true),
    ("ERROR", " fail: mo is not inline or closed ", true),
    ("IDLE", "FAIL:MO IS NOT INLINE OR CLOSED", false),
    ("MAINTENANCE", "MO IS NOT INLINE OR CLOSED", false),
    ("OFFLINE", "FAIL:MO IS NOT INLINE OR CLOSED", false),
    ("ERROR", "MO IS NOT INLINE OR CLOSED sensor fault", false),
    ("ERROR", "NOT MO IS NOT INLINE OR CLOSED", false),
    ("ERROR", "MO IS NOT INLINE", false),
    (" alarm ", " target reached (full) ", true),
    ("MAINTENANCE", "Target Reached (Full)", false),
    ("RUN", "Target Reached (Full)", false),
    ("OFFLINE", "Target Reached (Full)", false),
    ("ERROR", "Target Reached (Full) sensor fault", false),
    ("ERROR", "Not Target Reached (Full)", false),
    ("ERROR", null, false),
    (null, "Target Reached (Full)", false)
};
foreach (var item in cases)
{
    if (WorkOrderCompletion.IsTargetReachedAlarm(item.Status, item.Message) != item.Expected)
        throw new Exception($"Unexpected completion decision: {item.Status} / {item.Message}");
}
Console.WriteLine($"Passed {cases.Length} target-reached alarm checks.");
