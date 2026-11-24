using AgencyHub.Modules.Insights.Contracts;

namespace AgencyHub.Modules.Performance.Application;

internal sealed class PerformanceMetrics : ISiteMetricsProvider
{
    private readonly PerformanceQueries _queries;

    public PerformanceMetrics(PerformanceQueries queries)
    {
        _queries = queries;
    }

    public async Task<IReadOnlyList<SiteMetric>> GetMetricsAsync(CancellationToken cancellationToken) =>
        (await _queries.SitesAsync(cancellationToken))
            .Where(s => s.IsEnabled)
            .SelectMany(s => new[]
            {
                new SiteMetric(s.WebsiteId, "performance.mobile", "Mobil performans", s.Mobile?.Score, "/100", true),
                new SiteMetric(s.WebsiteId, "performance.desktop", "Masaüstü performans", s.Desktop?.Score, "/100", true),
            })
            .ToList();
}