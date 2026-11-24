using System.Text.Json;
using AgencyHub.Modules.Actions.Contracts;
using AgencyHub.Modules.Performance.Domain;
using AgencyHub.Modules.Performance.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgencyHub.Modules.Performance.Application;

internal enum RunOutcome
{
    Done = 0,
    Skipped = 1,
    QuotaExceeded = 2,
}

/// <summary>Tests one site on mobile and desktop. Must be called inside the site's tenant scope.</summary>
internal sealed partial class PerformanceTestRunner
{
    private static readonly TimeSpan Retention = TimeSpan.FromDays(180);

    private readonly PerformanceModuleDbContext _db;
    private readonly PageSpeedClient _psi;
    private readonly IFindingSink _findings;
    private readonly TimeProvider _timeProvider;
    private readonly IOptions<PerformanceOptions> _options;
    private readonly ILogger<PerformanceTestRunner> _logger;

    public PerformanceTestRunner(
        PerformanceModuleDbContext db, PageSpeedClient psi, IFindingSink findings, TimeProvider timeProvider,
        IOptions<PerformanceOptions> options, ILogger<PerformanceTestRunner> logger)
    {
        _db = db;
        _psi = psi;
        _findings = findings;
        _timeProvider = timeProvider;
        _options = options;
        _logger = logger;
    }

    public async Task<RunOutcome> RunAsync(Guid performanceSiteId, CancellationToken cancellationToken)
    {
        var site = await _db.Sites.SingleOrDefaultAsync(s => s.Id == performanceSiteId && s.IsEnabled, cancellationToken);
        if (site is null)
        {
            return RunOutcome.Skipped;
        }

        var mobile = await _psi.RunAsync(site.Url, Strategy.Mobile, cancellationToken);
        if (mobile.Failure == PsiFailure.QuotaExceeded)
        {
            // No run is recorded and the site stays due (retried after the scheduler's backoff); the panel shows why.
            site.RecordError(mobile.Detail ?? "PageSpeed Insights kotası doldu.", _timeProvider.GetUtcNow());
            await _db.SaveChangesAsync(cancellationToken);
            return RunOutcome.QuotaExceeded;
        }

        var desktop = mobile.Measurement is null ? null : await _psi.RunAsync(site.Url, Strategy.Desktop, cancellationToken);
        var now = _timeProvider.GetUtcNow();

        _db.Runs.Add(ToRun(site.WebsiteId, Strategy.Mobile, now, mobile));
        if (desktop is not null && desktop.Failure != PsiFailure.QuotaExceeded)
        {
            _db.Runs.Add(ToRun(site.WebsiteId, Strategy.Desktop, now, desktop));
        }

        var options = _options.Value;
        site.RunFinished(
            now,
            mobile.Measurement is null ? TimeSpan.FromHours(options.RetryAfterFailureHours) : TimeSpan.FromHours(options.RunIntervalHours),
            mobile.Measurement is null ? mobile.Detail ?? "Bilinmeyen hata." : null);
        await _db.SaveChangesAsync(cancellationToken);

        if (mobile.Measurement is { } m)
        {
            var findings = PerformanceRules.Evaluate(site.Url, m, desktop?.Measurement);
            await _findings.SyncAsync(site.WebsiteId, PerformanceRules.Source, findings, cancellationToken);
            LogCompleted(_logger, site.WebsiteId, m.Score, desktop?.Measurement?.Score);
        }
        else
        {
            LogFailed(_logger, site.WebsiteId, mobile.Detail ?? mobile.Failure.ToString());
        }

        var cutoff = now - Retention;
        await _db.Runs.Where(r => r.WebsiteId == site.WebsiteId && r.RunAtUtc < cutoff).ExecuteDeleteAsync(cancellationToken);

        return desktop?.Failure == PsiFailure.QuotaExceeded ? RunOutcome.QuotaExceeded : RunOutcome.Done;
    }

    private static PerformanceRun ToRun(Guid websiteId, Strategy strategy, DateTimeOffset now, PsiResult result) =>
        result.Measurement is { } m
            ? PerformanceRun.Completed(websiteId, strategy, now, m, JsonSerializer.Serialize(m.Opportunities))
            : PerformanceRun.Failed(websiteId, strategy, now, result.Detail ?? "Bilinmeyen hata.");

    [LoggerMessage(Level = LogLevel.Information, Message = "Performance test of website {WebsiteId}: mobile {Mobile}, desktop {Desktop}")]
    private static partial void LogCompleted(ILogger logger, Guid websiteId, int mobile, int? desktop);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Performance test of website {WebsiteId} failed: {Reason}")]
    private static partial void LogFailed(ILogger logger, Guid websiteId, string reason);
}
