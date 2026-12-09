using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace RotorMonitor.Api.Data;

internal static class OperationalCodes
{
    internal static short ToCode(string value, IReadOnlyDictionary<string, short> values, string contract) =>
        values.TryGetValue(value.Trim().ToUpperInvariant(), out var code) ? code
            : throw new InvalidOperationException($"Unknown {contract} '{value}'.");

    internal static string FromCode(short code, IReadOnlyDictionary<short, string> values, string contract) =>
        values.TryGetValue(code, out var value) ? value
            : throw new InvalidOperationException($"Unknown {contract} code '{code}'.");
}

public sealed class IssueCategoryValueConverter() : ValueConverter<string, short>(v => ToCode(v), v => FromCode(v))
{
    private static readonly Dictionary<string, short> Codes = new(StringComparer.Ordinal) { ["WO_CLOSED_OR_FULL"] = 1, ["LINE_LOCKED"] = 2, ["ARCHIVED_LATE_RESULT"] = 3 };
    private static readonly Dictionary<short, string> Values = Codes.ToDictionary(x => x.Value, x => x.Key);
    public static short ToCode(string value) => OperationalCodes.ToCode(value, Codes, "issue category");
    public static string FromCode(short code) => OperationalCodes.FromCode(code, Values, "issue category");
}

public sealed class IssueStatusValueConverter() : ValueConverter<string, short>(v => ToCode(v), v => FromCode(v))
{
    private static readonly Dictionary<string, short> Codes = new(StringComparer.Ordinal) { ["OPEN"] = 1, ["ACKNOWLEDGED"] = 2, ["VERIFYING"] = 3, ["RESOLVED"] = 4 };
    private static readonly Dictionary<short, string> Values = Codes.ToDictionary(x => x.Value, x => x.Key);
    public static short ToCode(string value) => OperationalCodes.ToCode(value, Codes, "issue status");
    public static string FromCode(short code) => OperationalCodes.FromCode(code, Values, "issue status");
}

public sealed class IssueActionValueConverter() : ValueConverter<string, short>(v => ToCode(v), v => FromCode(v))
{
    private static readonly Dictionary<string, short> Codes = new(StringComparer.Ordinal) { ["OPENED"] = 1, ["REOPENED"] = 2, ["ACKNOWLEDGED"] = 3, ["CORRECTION_DETECTED"] = 4, ["AUTO_RESOLVED"] = 5, ["MANUALLY_RESOLVED"] = 6 };
    private static readonly Dictionary<short, string> Values = Codes.ToDictionary(x => x.Value, x => x.Key);
    public static short ToCode(string value) => OperationalCodes.ToCode(value, Codes, "issue action");
    public static string FromCode(short code) => OperationalCodes.FromCode(code, Values, "issue action");
}

public sealed class ActivityEventTypeValueConverter() : ValueConverter<string, short>(v => ToCode(v), v => FromCode(v))
{
    private static readonly Dictionary<string, short> Codes = new(StringComparer.Ordinal) { ["WORK_ORDER_STARTED"] = 1, ["WORK_ORDER_CHANGED"] = 2, ["OPERATOR_STARTED"] = 3, ["OPERATOR_CHANGED"] = 4 };
    private static readonly Dictionary<short, string> Values = Codes.ToDictionary(x => x.Value, x => x.Key);
    public static short ToCode(string value) => OperationalCodes.ToCode(value, Codes, "activity event type");
    public static string FromCode(short code) => OperationalCodes.FromCode(code, Values, "activity event type");
}

public sealed class RegistrationSourceValueConverter() : ValueConverter<string, short>(v => ToCode(v), v => FromCode(v))
{
    private static readonly Dictionary<string, short> Codes = new(StringComparer.Ordinal) { ["BALANCE_RESULT"] = 1, ["PRODUCTION_RESULT"] = 2, ["HEARTBEAT"] = 3 };
    private static readonly Dictionary<short, string> Values = Codes.ToDictionary(x => x.Value, x => x.Key);
    public static short ToCode(string value) => OperationalCodes.ToCode(value, Codes, "registration source");
    public static string FromCode(short code) => OperationalCodes.FromCode(code, Values, "registration source");
}

public sealed class CompletionSourceValueConverter() : ValueConverter<string, short>(v => ToCode(v), v => FromCode(v))
{
    private static readonly Dictionary<string, short> Codes = new(StringComparer.Ordinal) { ["MES_TARGET_QUANTITY"] = 1, ["TARGET_REACHED_ALARM"] = 2, ["MO_NOT_INLINE_OR_CLOSED_ALARM"] = 3, ["MANUAL"] = 4, ["TARGET_QUANTITY"] = 5, ["LOCAL_PART_TARGETS_REACHED"] = 6 };
    private static readonly Dictionary<short, string> Values = Codes.ToDictionary(x => x.Value, x => x.Key);
    public static short ToCode(string value) => OperationalCodes.ToCode(value, Codes, "completion source");
    public static string FromCode(short code) => OperationalCodes.FromCode(code, Values, "completion source");
}
