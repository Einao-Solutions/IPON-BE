using patentdesign.Enums;
using patentdesign.Utils;
using Xunit;

namespace patentdesign.Tests.Services;

public class PaymentVerifierTests
{
    private static Func<string, Task<RemitaResponseClass?>> Lookup(string? status, string rrr, double amount = 1000) =>
        _ => Task.FromResult<RemitaResponseClass?>(status == null ? null : new RemitaResponseClass { status = status, rrr = rrr, amount = amount });

    [Fact]
    public async Task Paid_WhenStatus00AndRrrMatches()
    {
        var r = await PaymentVerifier.VerifyAsync(Lookup("00", "123456789012"), "123456789012");
        Assert.True(r.IsPaid);
    }

    [Theory]
    [InlineData("021")]
    [InlineData("01")]
    [InlineData("")]
    public async Task NotPaid_WhenStatusIsNot00(string status)
    {
        var r = await PaymentVerifier.VerifyAsync(Lookup(status, "123456789012"), "123456789012");
        Assert.Equal(PaymentVerificationOutcome.NotPaid, r.Outcome);
    }

    [Fact]
    public async Task Unverifiable_WhenProviderReturnsNull()
    {
        var r = await PaymentVerifier.VerifyAsync(Lookup(null, ""), "123456789012");
        Assert.Equal(PaymentVerificationOutcome.Unverifiable, r.Outcome);
    }

    [Fact]
    public async Task Unverifiable_WhenProviderThrows()
    {
        var r = await PaymentVerifier.VerifyAsync(_ => throw new HttpRequestException(), "123456789012");
        Assert.Equal(PaymentVerificationOutcome.Unverifiable, r.Outcome);
    }

    [Fact]
    public async Task Mismatch_WhenRrrDiffers()
    {
        var r = await PaymentVerifier.VerifyAsync(Lookup("00", "999999999999"), "123456789012");
        Assert.Equal(PaymentVerificationOutcome.ReferenceMismatch, r.Outcome);
    }

    [Fact]
    public async Task Mismatch_WhenReferenceMissing()
    {
        var r = await PaymentVerifier.VerifyAsync(Lookup("00", "x"), null);
        Assert.Equal(PaymentVerificationOutcome.ReferenceMismatch, r.Outcome);
    }

    [Fact]
    public async Task NotPaid_WhenAmountDiffers()
    {
        var r = await PaymentVerifier.VerifyAsync(Lookup("00", "123456789012", 500), "123456789012", 1000m);
        Assert.Equal(PaymentVerificationOutcome.NotPaid, r.Outcome);
    }

    [Theory]
    [InlineData("2026-05-14 08:41:11.0", "2026-05-14T07:41:11Z")]
    [InlineData("2026-05-14 00:00:00.0", "2026-05-13T23:00:00Z")]
    [InlineData("2026-05-14 23:59:59.0", "2026-05-14T22:59:59Z")]
    [InlineData("2026-05-14T23:30:00Z", "2026-05-14T23:30:00Z")]
    [InlineData("2026-05-15 00:30:00+01:00", "2026-05-14T23:30:00Z")]
    [InlineData("14 May, 2026", "2026-05-14T00:00:00Z")]
    public void PaymentDate_ParsesWithTheCorrectTimeZone(string input, string expected)
    {
        var expectedUtc = DateTime.Parse(expected, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal);

        Assert.True(AppTime.TryParseToUtc(input, out var actual));
        Assert.Equal(expectedUtc, actual);
        Assert.Equal(DateTimeKind.Utc, actual.Kind);
    }

    [Theory]
    [InlineData("2026-05-14T22:59:59Z", 2026, 5, 14)]
    [InlineData("2026-05-14T23:00:00Z", 2026, 5, 15)]
    [InlineData("2026-12-31T23:30:00Z", 2027, 1, 1)]
    public void LagosDate_UsesNigeriaCalendarDay(string input, int year, int month, int day)
    {
        var utc = DateTime.Parse(input, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal);

        Assert.Equal(new DateOnly(year, month, day), AppTime.LagosDate(utc));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a date")]
    public void PaymentDate_InvalidValuesAreRejected(string? input)
    {
        Assert.False(AppTime.TryParseToUtc(input, out _));
    }

    [Fact]
    public void PaymentDate_MongoRoundTripPreservesInstantAndLagosDate()
    {
        var utc = AppTime.ParseToUtc("2026-05-15 00:30:00.0");
        var bson = new MongoDB.Bson.BsonDateTime(utc);
        var storedUtc = bson.ToUniversalTime();

        Assert.Equal(new DateTime(2026, 5, 14, 23, 30, 0, DateTimeKind.Utc), storedUtc);
        Assert.Equal(new DateOnly(2026, 5, 15), AppTime.LagosDate(storedUtc));
        Assert.Equal(new DateOnly(2033, 5, 15), AppTime.LagosDate(storedUtc).AddYears(7));
    }
}
