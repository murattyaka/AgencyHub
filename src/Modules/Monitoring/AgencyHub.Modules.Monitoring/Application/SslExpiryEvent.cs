using System.Globalization;
using AgencyHub.Modules.Automation.Contracts;
using AgencyHub.Modules.Monitoring.Domain;

namespace AgencyHub.Modules.Monitoring.Application;

/// <summary>
/// "SSL sertifikası yakında bitiyor" as a workflow trigger. Raised when a valid certificate has at most
/// <see cref="WarningDays"/> days left. The source key contains the expiry date, so each certificate is reported once
/// (a renewed certificate has a new date and can report again).
/// </summary>
internal static class SslExpiryEvent
{
    /// <summary>Default of the agency setting <c>monitoring.sslWarningDays</c>.</summary>
    public const int WarningDays = 30;

    /// <param name="site">The monitored site with its last certificate reading.</param>
    /// <param name="now">Current time.</param>
    /// <param name="warningDays">Agency parameter; defaults to <see cref="WarningDays"/>.</param>
    /// <returns>The event, or null when there is nothing to report (no HTTPS, unreadable, expired, or far from expiry).</returns>
    public static AutomationEvent? Build(MonitoredSite site, DateTimeOffset now, int warningDays = WarningDays)
    {
        if (!site.IsHttps || site.SslValid is not true || site.SslNotAfterUtc is not { } notAfter)
        {
            return null;
        }

        var daysLeft = (int)Math.Floor((notAfter - now).TotalDays);
        if (daysLeft < 0 || daysLeft > warningDays)
        {
            return null; // expired certificates are covered by the "ssl.expired" finding
        }

        return new AutomationEvent(
            AutomationEventTypes.SslExpiring,
            $"ssl-expiring:{site.WebsiteId:N}:{notAfter:yyyyMMdd}",
            new Dictionary<string, string?>
            {
                ["websiteId"] = site.WebsiteId.ToString(),
                ["websiteName"] = site.Name,
                ["url"] = site.Url,
                ["daysLeft"] = daysLeft.ToString(CultureInfo.InvariantCulture),
                ["expiresOn"] = notAfter.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
            });
    }
}
