using patentdesign.Models;

namespace patentdesign.Utils;

public static class RenewalHelper
{
    public static string GetRenewalSequence(Filling file, string applicationId)
    {
        var renewals = file.ApplicationHistory?
            .Where(a => a.ApplicationType == FormApplicationTypes.LicenseRenewal)
            .OrderBy(a => a.ApplicationDate)
            .ToList();
        var index = renewals?.FindIndex(a => a.id == applicationId) ?? -1;
        if (index < 0)
            return "N/A";

        var number = index + 1;
        var suffix = (number % 100) is 11 or 12 or 13
            ? "th"
            : (number % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" };
        return $"{number}{suffix} Renewal";
    }
}
