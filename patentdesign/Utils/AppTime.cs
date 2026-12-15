using System.Globalization;

namespace patentdesign.Utils;

/// <summary>
/// Central time helpers. Persist instants as UTC (DateTime.UtcNow); use LagosNow only for
/// human-facing text and calendar-day calculations; parse external date strings with ParseToUtc.
/// </summary>
public static class AppTime
{
    public static readonly TimeZoneInfo LagosZone = ResolveLagosZone();

    public static DateTime LagosNow => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, LagosZone);

    public static DateOnly LagosDate(DateTime utc) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, LagosZone));

    /// <summary>
    /// Parses an external date string into a UTC DateTime.
    /// - Strings with an explicit offset/Z are converted to UTC.
    /// - Date-only strings (no time component) are kept on the same calendar day at 00:00 UTC.
    /// - Strings with a wall-clock time and no offset are treated as Lagos (WAT) time.
    /// </summary>
    public static bool TryParseToUtc(string? value, out DateTime result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var text = value.Trim();
        var hasTime = System.Text.RegularExpressions.Regex.IsMatch(text, @"\d{1,2}:\d{2}") ||
                      System.Text.RegularExpressions.Regex.IsMatch(text, @"\b\d{1,2}\s*(AM|PM)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var hasOffset = text.EndsWith("Z", StringComparison.OrdinalIgnoreCase) ||
                        (hasTime && System.Text.RegularExpressions.Regex.IsMatch(text, @"[+-]\d{2}:?\d{2}$"));

        if (hasOffset)
        {
            if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto) &&
                !DateTimeOffset.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.None, out dto))
            {
                return false;
            }

            result = dto.UtcDateTime;
            return true;
        }

        if (!DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) &&
            !DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.None, out parsed))
        {
            return false;
        }

        result = hasTime
            ? TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(parsed, DateTimeKind.Unspecified), LagosZone)
            : DateTime.SpecifyKind(parsed.Date, DateTimeKind.Utc);
        return true;
    }

    public static DateTime ParseToUtc(string? value)
    {
        if (TryParseToUtc(value, out var result))
        {
            return result;
        }

        Serilog.Log.Warning("AppTime.ParseToUtc could not parse date value {Value}", value);
        throw new FormatException($"Invalid date value '{value}'.");
    }

    private static TimeZoneInfo ResolveLagosZone()
    {
        foreach (var id in new[] { "Africa/Lagos", "W. Central Africa Standard Time" })
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (TimeZoneNotFoundException)
            {
            }
            catch (InvalidTimeZoneException)
            {
            }
        }

        Serilog.Log.Warning("Lagos time zone not found on host; falling back to fixed UTC+1");
        return TimeZoneInfo.CreateCustomTimeZone("WAT", TimeSpan.FromHours(1), "West Africa Time", "West Africa Time");
    }
}
