using AgencyHub.Modules.Insights.Contracts;

namespace AgencyHub.Modules.Work.Application;

internal sealed class WorkMetrics : ISiteMetricsProvider
{
    private readonly WorkService _work;

    public WorkMetrics(WorkService work)
    {
        _work = work;
    }

    public async Task<IReadOnlyList<SiteMetric>> GetMetricsAsync(CancellationToken cancellationToken)
    {
        var s = await _work.SummaryAsync(cancellationToken);
        return
        [
            new SiteMetric(null, "tasks.open", "Açık görev", s.Todo + s.InProgress + s.Review, null, false),
            new SiteMetric(null, "tasks.overdue", "Geciken görev", s.Overdue, null, false),
        ];
    }
}