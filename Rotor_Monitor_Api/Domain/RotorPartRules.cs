using System.Text.RegularExpressions;

namespace RotorMonitor.Api.Domain;

public enum RotorPartKind { Unknown, Single, Front, Rear }

public static partial class RotorPartRules
{
    [GeneratedRegex(@"^ROTOR\s+ASSY\b\s*(?:\(\s*([FR])\s*\)|(?!\())", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RotorName();

    [GeneratedRegex(@"\(\s*([FR])\s*\)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RotorSideSuffix();

    public static RotorPartKind Classify(string? partName)
    {
        var match = RotorName().Match(partName?.Trim() ?? "");
        if (!match.Success) return RotorPartKind.Unknown;
        var side = match.Groups[1].Value;
        var suffix = RotorSideSuffix().Match(partName!.Trim());
        if (suffix.Success)
        {
            if (side.Length > 0 && !string.Equals(side, suffix.Groups[1].Value, StringComparison.OrdinalIgnoreCase))
                return RotorPartKind.Unknown;
            side = suffix.Groups[1].Value;
        }
        return side.ToUpperInvariant() switch
        {
            "F" => RotorPartKind.Front,
            "R" => RotorPartKind.Rear,
            _ => RotorPartKind.Single
        };
    }

    // Both counts include accepted, pending and uncertain deliveries.
    // Evaluate while holding the WO quota lock in the reservation transaction.
    public static bool HasSharedQuota(int workOrderPlan, int partPlan, RotorPartKind side,
        long frontReserved, long rearReserved)
    {
        if (side is not (RotorPartKind.Front or RotorPartKind.Rear) ||
            workOrderPlan <= 0 || partPlan <= 0 || frontReserved < 0 || rearReserved < 0 ||
            frontReserved >= workOrderPlan || rearReserved >= workOrderPlan ||
            frontReserved + rearReserved >= workOrderPlan) return false;
        var sideReserved = side == RotorPartKind.Front ? frontReserved : rearReserved;
        return sideReserved < partPlan && sideReserved < (workOrderPlan + 1L) / 2;
    }
}
