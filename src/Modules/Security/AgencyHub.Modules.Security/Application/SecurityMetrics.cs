using AgencyHub.Modules.Insights.Contracts;

namespace AgencyHub.Modules.Security.Application;

internal sealed class SecurityMetrics : ISiteMetricsProvider
{
    private readonly SecurityQueries _queries;

    public SecurityMetrics(SecurityQueries queries)
    {
        _queries = queries;
    }

    public async Task<IReadOnlyList<SiteMetric>> GetMetricsAsync(CancellationToken cancellationToken) =>
        (await _queries.SitesAsync(cancellationToken))
            .Select(s => new SiteMetric(s.WebsiteId, "security.risk", "Güvenlik risk skoru", s.RiskScore, "/100", true))
            .ToList();
}