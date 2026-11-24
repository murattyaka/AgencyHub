using AgencyHub.Modules.Insights.Contracts;

namespace AgencyHub.Modules.Seo.Application;

internal sealed class SeoMetrics : ISiteMetricsProvider
{
    private readonly SeoQueries _queries;

    public SeoMetrics(SeoQueries queries)
    {
        _queries = queries;
    }

    public async Task<IReadOnlyList<SiteMetric>> GetMetricsAsync(CancellationToken cancellationToken) =>
        (await _queries.SitesAsync(cancellationToken))
            .Where(s => s.IsEnabled)
            .SelectMany(s => new[]
            {
                new SiteMetric(s.WebsiteId, "seo.score", "SEO skoru", s.Latest?.SeoScore, "/100", true),
                new SiteMetric(s.WebsiteId, "content.score", "İçerik skoru", s.Latest?.ContentScore, "/100", true),
            })
            .ToList();
}