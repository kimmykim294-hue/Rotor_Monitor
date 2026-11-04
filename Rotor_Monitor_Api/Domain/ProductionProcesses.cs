namespace RotorMonitor.Api.Domain;

public static class ProductionProcesses
{
    public const string ActiveBalance = "ACTIVE_BALANCE";
    public const string AutoInsertMagnetRubber = "AUTO_INSERT_MAGNET_RUBBER";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        ActiveBalance,
        AutoInsertMagnetRubber
    };

    public static string Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? ActiveBalance : value.Trim().ToUpperInvariant();
}
