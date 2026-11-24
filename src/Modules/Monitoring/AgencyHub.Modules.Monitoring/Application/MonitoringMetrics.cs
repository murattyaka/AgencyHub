using AgencyHub.Modules.Insights.Contracts;

namespace AgencyHub.Modules.Monitoring.Application;

internal sealed class MonitoringMetrics : ISiteMetricsProvider
{
    private readonly MonitoringQueries _queries;

    public MonitoringMetrics(MonitoringQueries queries)
    {
        _queries = queries;
    }

    public async Task<IReadOnlyList<SiteMetric>> GetMetricsAsync(CancellationToken cancellationToken) =>
        (await _queries.SitesAsync(cancellationToken))
            .Where(s => s.IsEnabled)
            .SelectMany(s => new[]
            {
                new SiteMetric(s.WebsiteId, "uptime.30d", "Uptime (30 gün)", s.Uptime30dPercent, "%", true),
                new SiteMetric(s.WebsiteId, "response.last", "Son yanıt süresi", s.LastResponseTimeMs, "ms", false),
            })
            .ToList();
}