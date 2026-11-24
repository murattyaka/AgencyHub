using System.Globalization;
using System.Net;
using AgencyHub.Infrastructure.Email;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Integrations.Contracts;
using AgencyHub.Modules.Monitoring.Domain;
using AgencyHub.SharedKernel;

namespace AgencyHub.Modules.Monitoring.Application;

/// <summary>Down / recovery e-mails to the agency's Owners and Admins (tenant-scoped recipient lookup).</summary>
internal sealed class MonitoringNotifier
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    private static readonly TimeZoneInfo TurkeyTime = FindTurkeyTimeZone();

    private readonly IAgencyMemberDirectory _members;
    private readonly IEmailSender _email;
    private readonly IEnumerable<IAgencyNotifier> _chat;

    /// <param name="members">Recipient lookup (tenant-scoped).</param>
    /// <param name="email">E-mail sender.</param>
    /// <param name="chat">Chat channels (Teams/Telegram); empty when the Integrations module is not registered.</param>
    public MonitoringNotifier(IAgencyMemberDirectory members, IEmailSender email, IEnumerable<IAgencyNotifier> chat)
    {
        _members = members;
        _email = email;
        _chat = chat;
    }

    public async Task SiteDownAsync(MonitoredSite site, Incident incident, CancellationToken cancellationToken)
    {
        var subject = $"[{ProductInfo.Name}] {site.Name} erişilemiyor";
        var rows = new (string, string)[]
        {
            ("Site", site.Url),
            ("Başlangıç", Format(incident.StartedAtUtc)),
            ("Olası neden", incident.Cause),
            ("Önerilen çözüm", incident.Recommendation),
        };
        await SendAsync(subject, $"{site.Name} şu anda erişilemiyor.", rows, cancellationToken);
        await ChatAsync(AgencyNotificationKind.SiteDown, $"🔴 {site.Name} erişilemiyor", rows, cancellationToken);
    }

    public async Task SiteRecoveredAsync(MonitoredSite site, Incident incident, CancellationToken cancellationToken)
    {
        var duration = (incident.ResolvedAtUtc ?? incident.StartedAtUtc) - incident.StartedAtUtc;
        var subject = $"[{ProductInfo.Name}] {site.Name} tekrar erişilebilir";
        var rows = new (string, string)[]
        {
            ("Site", site.Url),
            ("Kesinti süresi", FormatDuration(duration)),
            ("Kesinti nedeni", incident.Cause),
        };
        await SendAsync(subject, $"{site.Name} yeniden yanıt veriyor.", rows, cancellationToken);
        await ChatAsync(AgencyNotificationKind.SiteRecovered, $"🟢 {site.Name} yeniden erişilebilir", rows, cancellationToken);
    }

    private async Task ChatAsync(AgencyNotificationKind kind, string title, (string Label, string Value)[] rows, CancellationToken cancellationToken)
    {
        var notification = new AgencyNotification(kind, title, rows.Select(r => new NotificationFact(r.Label, r.Value)).ToList());
        foreach (var notifier in _chat)
        {
            await notifier.NotifyAsync(notification, cancellationToken);
        }
    }

    private async Task SendAsync(string subject, string headline, (string Label, string Value)[] rows, CancellationToken cancellationToken)
    {
        var recipients = (await _members.GetAdministratorsAsync(cancellationToken)).Select(m => m.Email).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (recipients.Length == 0)
        {
            return;
        }

        // Every dynamic value is HTML-encoded: site names and server texts are user/attacker controlled.
        var html = $"""
            <div style="font-family:Segoe UI,Arial,sans-serif;font-size:14px;color:#1b2333">
              <h2 style="margin:0 0 12px">{WebUtility.HtmlEncode(headline)}</h2>
              <table cellpadding="6" style="border-collapse:collapse">
                {string.Concat(rows.Select(r => $"<tr><td style=\"color:#5b6b85\">{WebUtility.HtmlEncode(r.Label)}</td><td>{WebUtility.HtmlEncode(r.Value)}</td></tr>"))}
              </table>
              <p style="color:#5b6b85;font-size:12px">Bu e-posta {ProductInfo.Name} izleme sistemi tarafından otomatik gönderildi.</p>
            </div>
            """;
        var text = headline + Environment.NewLine + string.Join(Environment.NewLine, rows.Select(r => $"{r.Label}: {r.Value}"));

        await _email.SendAsync(new EmailMessage(recipients, subject, html, text), cancellationToken);
    }

    private static string Format(DateTimeOffset value) =>
        TimeZoneInfo.ConvertTime(value, TurkeyTime).ToString("dd.MM.yyyy HH:mm", Turkish) + " (TSİ)";

    private static string FormatDuration(TimeSpan duration) =>
        duration.TotalHours >= 1
            ? $"{(int)duration.TotalHours} sa {duration.Minutes} dk"
            : $"{Math.Max(1, (int)Math.Round(duration.TotalMinutes))} dk";

    private static TimeZoneInfo FindTurkeyTimeZone()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul");
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.Utc;
        }
    }
}
