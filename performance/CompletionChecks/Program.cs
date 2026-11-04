using RotorMonitor.Api.Domain;

var cases = new (string? Status, string? Message, bool Expected)[]
{
    ("ALARM", "Target Reached (Full)", true),
    ("ERROR", "Target Reached (Full)", true),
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
