namespace AgencyHub.Modules.Insights.Contracts;

/// <param name="WebsiteId">Null for agency-level metrics (e.g. open tasks).</param>
/// <param name="Key">Stable key, e.g. "uptime.30d" or "seo.score".</param>
/// <param name="Label">User-facing Turkish label.</param>
/// <param name="Value">Null when not measured yet (never invented).</param>
/// <param name="Unit">"%", "ms", "/100" … or null.</param>
/// <param name="HigherIsBetter">Direction, so reports and the advisor can judge values.</param>
public sealed record SiteMetric(Guid? WebsiteId, string Key, string Label, double? Value, string? Unit, bool HigherIsBetter);

/// <summary>
/// Implemented by analysis modules (Monitoring, SEO, Performance, Security, Work) so that reports and the AI advisor
/// can read a cross-module summary without referencing module internals. Tenant-scoped.
/// </summary>
public interface ISiteMetricsProvider
{
    Task<IReadOnlyList<SiteMetric>> GetMetricsAsync(CancellationToken cancellationToken);
}
