using System.Globalization;
using AgencyHub.Modules.Automation.Contracts;
using AgencyHub.Modules.Domains.Domain;

namespace AgencyHub.Modules.Domains.Application;

/// <summary>"Alan adı bitiyor" as a workflow trigger: once per expiry date, when the registration is close to its end.</summary>
internal static class DomainExpiryEvent
{
    /// <summary>Default of the agency setting <c>domains.expiryWarningDays</c>.</summary>
    public const int WarningDays = 30;

    /// <returns>The event, or null when the expiry is unknown, already past or still far away.</returns>
    public static AutomationEvent? Build(DomainProfile profile, DateTimeOffset now, int warningDays = WarningDays)
    {
        if (profile.ExpiresAtUtc is not { } expires)
        {
            return null;
        }

        var daysLeft = (int)Math.Floor((expires - now).TotalDays);
        if (daysLeft < 0 || daysLeft > warningDays)
        {
            return null; // an expired domain is covered by the "domain.expired" finding
        }

        return new AutomationEvent(
            AutomationEventTypes.DomainExpiring,
            $"domain-expiring:{profile.Id:N}:{expires:yyyyMMdd}", // a renewal moves the date and re-arms the event
            new Dictionary<string, string?>
            {
                ["websiteId"] = profile.WebsiteId.ToString(),
                ["domain"] = profile.Domain,
                ["daysLeft"] = daysLeft.ToString(CultureInfo.InvariantCulture),
                ["expiresOn"] = expires.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
                ["registrar"] = profile.Registrar,
            });
    }
}
