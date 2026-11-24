using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Security;
using System.Text;
using AgencyHub.Infrastructure;
using AgencyHub.Infrastructure.Email;
using AgencyHub.Infrastructure.Export;
using AgencyHub.Modules.Actions.Contracts;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Insights.Contracts;
using AgencyHub.Modules.Integrations.Contracts;
using AgencyHub.Modules.Website.Contracts;
using Microsoft.Extensions.Options;
using AgencyHub.SharedKernel;

namespace AgencyHub.Modules.Insights.Application;

internal sealed record ReportMetric(string Key, string Label, double? Value, string? Unit, bool HigherIsBetter);

internal sealed record ReportSite(Guid WebsiteId, string Name, string Url, IReadOnlyList<ReportMetric> Metrics, int OpenActions, int CriticalActions);

internal sealed record ReportAction(Guid Id, Guid WebsiteId, string WebsiteName, string Source, FindingSeverity Severity, string Title, string Evidence, string Recommendation, string? EstimatedEffort);

internal sealed record ReportData(
    DateTimeOffset GeneratedAtUtc,
    string AgencyName,
    int Sites,
    int OpenActions,
    int Critical,
    int High,
    int Medium,
    int Low,
    IReadOnlyList<ReportMetric> AgencyMetrics,
    IReadOnlyList<ReportSite> SiteRows,
    IReadOnlyList<ReportAction> TopActions);

/// <summary>Builds the executive report from the cross-module metric providers and the Action Center (tenant-scoped).</summary>
internal sealed class ReportBuilder
{
    private const int MaxActions = 200;

    private readonly IWebsiteDirectory _websites;
    private readonly IActionDirectory _actions;
    private readonly IEnumerable<ISiteMetricsProvider> _metrics;
    private readonly IAgencyNameProvider _agencyNames;
    private readonly TimeProvider _timeProvider;

    public ReportBuilder(IWebsiteDirectory websites, IActionDirectory actions, IEnumerable<ISiteMetricsProvider> metrics, IAgencyNameProvider agencyNames, TimeProvider timeProvider)
    {
        _websites = websites;
        _actions = actions;
        _metrics = metrics;
        _agencyNames = agencyNames;
        _timeProvider = timeProvider;
    }

    public async Task<ReportData> BuildAsync(CancellationToken cancellationToken)
    {
        var websites = await _websites.GetSummariesAsync(null, cancellationToken);
        var names = websites.ToDictionary(w => w.Id, w => w.Name);
        var actions = (await _actions.ListOpenAsync(MaxActions, cancellationToken))
            .Select(a => new ReportAction(a.Id, a.WebsiteId, names.GetValueOrDefault(a.WebsiteId, "—"), a.Source, a.Severity, a.Title, a.Evidence, a.Recommendation, a.EstimatedEffort))
            .ToList();

        var metrics = new List<SiteMetric>();
        foreach (var provider in _metrics)
        {
            metrics.AddRange(await provider.GetMetricsAsync(cancellationToken));
        }

        var rows = websites.Select(w => new ReportSite(
            w.Id,
            w.Name,
            w.Url,
            metrics.Where(m => m.WebsiteId == w.Id).Select(ToMetric).ToList(),
            actions.Count(a => a.WebsiteId == w.Id),
            actions.Count(a => a.WebsiteId == w.Id && a.Severity == FindingSeverity.Critical))).ToList();

        return new ReportData(
            _timeProvider.GetUtcNow(),
            await _agencyNames.GetCurrentAgencyNameAsync(cancellationToken) ?? "Ajans",
            websites.Count,
            actions.Count,
            actions.Count(a => a.Severity == FindingSeverity.Critical),
            actions.Count(a => a.Severity == FindingSeverity.High),
            actions.Count(a => a.Severity == FindingSeverity.Medium),
            actions.Count(a => a.Severity == FindingSeverity.Low),
            metrics.Where(m => m.WebsiteId is null).Select(ToMetric).ToList(),
            rows,
            actions.Take(20).ToList());
    }

    private static ReportMetric ToMetric(SiteMetric m) => new(m.Key, m.Label, m.Value is { } v ? Math.Round(v, 2) : null, m.Unit, m.HigherIsBetter);
}

/// <summary>Excel export and the e-mail/chat delivery of the executive report.</summary>
internal sealed class ReportDelivery
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    private static readonly string[] EmailMetricKeys = ["uptime.30d", "performance.mobile", "seo.score", "security.risk"];

    private readonly IAgencyMemberDirectory _members;
    private readonly IEmailSender _email;
    private readonly IEnumerable<IAgencyNotifier> _chat;
    private readonly IOptions<WebClientOptions> _web;

    public ReportDelivery(IAgencyMemberDirectory members, IEmailSender email, IEnumerable<IAgencyNotifier> chat, IOptions<WebClientOptions> web)
    {
        _members = members;
        _email = email;
        _chat = chat;
        _web = web;
    }

    public static byte[] ToExcel(ReportData report)
    {
        var metricKeys = report.SiteRows.SelectMany(s => s.Metrics).Select(m => (m.Key, m.Label, m.Unit)).Distinct().ToList();
        var summary = new XlsxWriter.Sheet("Özet", ["Gösterge", "Değer"],
        [
            ["Ajans", report.AgencyName],
            ["Rapor tarihi (UTC)", report.GeneratedAtUtc.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)],
            ["Web sitesi", report.Sites],
            ["Açık aksiyon", report.OpenActions],
            ["Kritik", report.Critical],
            ["Yüksek", report.High],
            ["Orta", report.Medium],
            ["Düşük", report.Low],
            .. report.AgencyMetrics.Select(m => (IReadOnlyList<object?>)[m.Label, m.Value]),
        ]);
        var sites = new XlsxWriter.Sheet("Siteler",
            ["Site", "Adres", .. metricKeys.Select(k => k.Unit is null ? k.Label : $"{k.Label} ({k.Unit})"), "Açık aksiyon", "Kritik"],
            report.SiteRows.Select(s => (IReadOnlyList<object?>)
            [
                s.Name, s.Url,
                .. metricKeys.Select(k => (object?)s.Metrics.FirstOrDefault(m => m.Key == k.Key)?.Value),
                s.OpenActions, s.CriticalActions,
            ]).ToList());
        var actions = new XlsxWriter.Sheet("Aksiyonlar", ["Önem", "Site", "Kaynak", "Başlık", "Tespit", "Öneri", "Tahmini iş"],
            report.TopActions.Select(a => (IReadOnlyList<object?>)[a.Severity.ToString(), a.WebsiteName, a.Source, a.Title, a.Evidence, a.Recommendation, a.EstimatedEffort]).ToList());
        return XlsxWriter.Write([summary, sites, actions]);
    }

    /// <returns>Number of e-mail recipients.</returns>
    public async Task<int> SendAsync(ReportData report, CancellationToken cancellationToken)
    {
        var recipients = (await _members.GetAdministratorsAsync(cancellationToken)).Select(m => m.Email).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var link = _web.Value.Link("reports");
        var date = report.GeneratedAtUtc.ToString("dd.MM.yyyy", Turkish);
        static string E(string s) => WebUtility.HtmlEncode(s);

        var siteRows = string.Concat(report.SiteRows.Select(s =>
            $"<tr><td>{E(s.Name)}</td>{string.Concat(EmailMetricKeys.Select(k => $"<td>{Format(s.Metrics.FirstOrDefault(m => m.Key == k))}</td>"))}<td>{s.OpenActions}</td></tr>"));
        var actionRows = string.Concat(report.TopActions.Take(10).Select(a =>
            $"<li><b>{E(a.Severity.ToString())}</b> · {E(a.WebsiteName)} · {E(a.Title)}<br><span style=\"color:#5b6b85\">{E(a.Recommendation)}</span></li>"));
        var html = $"""
            <div style="font-family:Segoe UI,Arial,sans-serif;font-size:14px;color:#1b2333">
              <h2 style="margin:0 0 4px">{E(report.AgencyName)} · haftalık durum raporu</h2>
              <p style="color:#5b6b85;margin:0 0 16px">{date}</p>
              <p><b>{report.Sites}</b> site · <b>{report.OpenActions}</b> açık aksiyon (kritik {report.Critical}, yüksek {report.High}, orta {report.Medium}, düşük {report.Low})</p>
              <table cellpadding="6" style="border-collapse:collapse;border:1px solid #dde3ee">
                <tr style="background:#f2f5fa"><th align="left">Site</th><th>Uptime 30g</th><th>Mobil perf.</th><th>SEO</th><th>Güvenlik</th><th>Açık aksiyon</th></tr>
                {siteRows}
              </table>
              <h3>Öncelikli işler</h3><ol>{actionRows}</ol>
              <p><a href="{E(link)}">Raporu {ProductInfo.Name}'da aç</a> (Excel olarak da indirilebilir)</p>
            </div>
            """;
        var text = $"{report.AgencyName} haftalık durum raporu ({date}){Environment.NewLine}{report.Sites} site, {report.OpenActions} açık aksiyon (kritik {report.Critical}).{Environment.NewLine}{link}";

        if (recipients.Length > 0)
        {
            await _email.SendAsync(new EmailMessage(recipients, $"[{ProductInfo.Name}] Haftalık rapor · {report.AgencyName}", html, text), cancellationToken);
        }

        var notification = new AgencyNotification(AgencyNotificationKind.Report, $"Haftalık rapor · {report.AgencyName}",
        [
            new NotificationFact("Site", report.Sites.ToString(CultureInfo.InvariantCulture)),
            new NotificationFact("Açık aksiyon", report.OpenActions.ToString(CultureInfo.InvariantCulture)),
            new NotificationFact("Kritik / Yüksek", $"{report.Critical} / {report.High}"),
        ], link);
        foreach (var chat in _chat)
        {
            await chat.NotifyAsync(notification, cancellationToken);
        }

        return recipients.Length;
    }

    private static string Format(ReportMetric? metric) =>
        metric?.Value is { } v ? v.ToString("0.#", Turkish) + (metric.Unit == "%" ? "%" : string.Empty) : "—";
}
