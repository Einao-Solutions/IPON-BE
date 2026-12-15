using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using patentdesign.Enums;
using patentdesign.Models;

namespace patentdesign.Utils
{
    public static class ExpiryDateRules
    {
        public const string NotTrademarkMessage = "Expiry date can only be set on trademark files";
        public const string WrongEntryTypeMessage = "Expiry date can only be set on registration or renewal entries";
        public const string NotAfterApplicationDateMessage = "Expiry date must be after the application date";
        public const string AuditField = "ExpiryDate";

        public static bool CanEditExpiryDate(ClaimsPrincipal? user) =>
            user != null && (user.IsInRole("SuperAdmin") || user.IsInRole("Tech"));

        /// <summary>Returns null when valid, otherwise a user-readable error message.</summary>
        public static string? Validate(FileTypes? fileType, FormApplicationTypes applicationType, DateTime applicationDate, DateTime? expiryDate)
        {
            if (fileType != FileTypes.TradeMark)
                return NotTrademarkMessage;
            if (applicationType != FormApplicationTypes.NewApplication && applicationType != FormApplicationTypes.LicenseRenewal)
                return WrongEntryTypeMessage;
            if (expiryDate == null || expiryDate.Value == default ||
                DateOnly.FromDateTime(expiryDate.Value) <= DateOnly.FromDateTime(applicationDate))
                return NotAfterApplicationDateMessage;
            return null;
        }

        /// <summary>
        /// Fills missing expiry dates on trademark registration/renewal entries (display only, not persisted).
        /// Same rules as payment processing: registration +7y, first renewal +7y, later renewals +14y.
        /// </summary>
        public static void FillMissingTrademarkExpiry(Filling file)
        {
            if (file?.Type != FileTypes.TradeMark || file.ApplicationHistory == null) return;
            var renewalCount = 0;
            foreach (var app in file.ApplicationHistory)
            {
                if (app.ApplicationType == FormApplicationTypes.NewApplication)
                {
                    app.ExpiryDate ??= DateOnly.FromDateTime(app.ApplicationDate.AddYears(7));
                }
                else if (app.ApplicationType == FormApplicationTypes.LicenseRenewal)
                {
                    renewalCount++;
                    app.ExpiryDate ??= DateOnly.FromDateTime(app.ApplicationDate.AddYears(renewalCount == 1 ? 7 : 14));
                }
            }
        }

        public static FileUpdateHistory BuildAudit(
            Filling file, string? applicationId, DateOnly? oldValue, DateOnly newValue,
            string? userId, string? userName, DateTime? timestamp = null) => new()
        {
            Id = Guid.NewGuid().ToString(),
            FileNumber = file.FileId,
            Title = file.TitleOfTradeMark ?? file.TitleOfInvention ?? file.TitleOfDesign ?? string.Empty,
            FileType = file.Type,
            UpdateType = AuditField,
            ApplicationId = applicationId,
            Field = AuditField,
            OldValue = oldValue?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            NewValue = newValue.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            AdminId = userId,
            AdminName = userName ?? userId ?? "unknown",
            DateUpdated = timestamp ?? DateTime.UtcNow
        };
    }

    /// <summary>Serializes DateOnly as an ISO 8601 UTC timestamp and accepts date or date-time input.</summary>
    public class IsoDateOnlyJsonConverter : JsonConverter<DateOnly>
    {
        public override DateOnly Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.String)
                throw new JsonException("Date must be a string.");
            var s = reader.GetString();
            if (DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                return d;
            if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var dt))
                return DateOnly.FromDateTime(dt);
            throw new JsonException($"Invalid date: {s}");
        }

        public override void Write(Utf8JsonWriter writer, DateOnly value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T00:00:00Z");
    }

    /// <summary>Applies the expiry-date converter to each nullable date in a status-update list.</summary>
    public class IsoDateOnlyListJsonConverter : JsonConverter<List<DateOnly?>>
    {
        private static JsonSerializerOptions WithDateConverter(JsonSerializerOptions options)
        {
            var dateOptions = new JsonSerializerOptions(options);
            dateOptions.Converters.Insert(0, new IsoDateOnlyJsonConverter());
            return dateOptions;
        }

        public override List<DateOnly?>? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            JsonSerializer.Deserialize<List<DateOnly?>>(ref reader, WithDateConverter(options));

        public override void Write(Utf8JsonWriter writer, List<DateOnly?> value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value, WithDateConverter(options));
    }
}
