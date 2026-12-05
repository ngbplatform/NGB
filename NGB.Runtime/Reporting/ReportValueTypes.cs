namespace NGB.Runtime.Reporting;

internal static class ReportValueTypes
{
    internal const string Date = "date";
    internal const string DateTime = "datetime";
    internal const string DateTimeOffset = "datetimeoffset";
    internal const string Time = "time";

    internal static string Normalize(string? type) => type?.Trim().ToLowerInvariant() ?? string.Empty;

    internal static bool IsIntegral(string type) => type is "int" or "int32" or "int64" or "long" or "short" or "byte";

    internal static bool IsFractional(string type) => type is "decimal" or "double" or "float" or "single";

    internal static bool IsNumeric(string type) => IsIntegral(type) || IsFractional(type);

    internal static bool IsTemporal(string type) => type is Date or DateTime or DateTimeOffset or Time;
}
