using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Insights.Infrastructure;
using AgencyHub.Modules.Settings.Contracts;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AgencyHub.Modules.Insights.Application;

/// <summary>Worker-only: on Monday mornings (Turkey time) sends the weekly report of every agency that enabled it.</summary>
internal sealed partial class WeeklyReportScheduler : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<WeeklyReportScheduler> _logger;

    public WeeklyReportScheduler(IServiceScopeFactory scopes, TimeProvider timeProvider, ILogger<WeeklyReportScheduler> logger)
    {
        _scopes = scopes;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>Monday 08:00–12:00 in the agency's time zone (default Türkiye), at most once per 6 days per agency.</summary>
    internal static bool IsDue(DateTimeOffset nowUtc, DateTimeOffset? lastSentUtc, TimeZoneInfo? zone = null)
    {
        var local = TimeZoneInfo.ConvertTime(nowUtc, zone ?? AgencyTimeZone.Resolve(null));
        return local.DayOfWeek == DayOfWeek.Monday && local.Hour is >= 8 and < 12
            && (lastSentUtc is null || nowUtc - lastSentUtc.Value > TimeSpan.FromDays(6));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10), _timeProvider);
        do
        {
            try
            {
                await TickAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogTickFailed(_logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal async Task TickAsync(CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        List<(Guid Id, Guid AgencyId, DateTimeOffset? LastSent)> candidates;
        using (var scope = _scopes.CreateScope())
        {
            // SECURITY REVIEWED: platform scheduler reads only the schedule fields across tenants.
            candidates = await scope.ServiceProvider.GetRequiredService<InsightsModuleDbContext>().Settings
                .IgnoreQueryFilters([TenantAwareDbContext.TenantFilterName]).AsNoTracking()
                .Where(s => s.WeeklyReportEnabled)
                .Select(s => new ValueTuple<Guid, Guid, DateTimeOffset?>(s.Id, s.AgencyId, s.LastReportSentAtUtc))
                .ToListAsync(cancellationToken);
        }

        foreach (var (id, agencyId, lastSent) in candidates)
        {
            try
            {
                using var scope = _scopes.CreateScope();
                scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(agencyId);
                var zone = scope.ServiceProvider.GetServices<ISettingsReader>().FirstOrDefault() is { } reader ? (await reader.GetAsync(cancellationToken)).TimeZone : AgencyTimeZone.Resolve(null);
                if (!IsDue(now, lastSent, zone))
                {
                    continue;
                }
                var report = await scope.ServiceProvider.GetRequiredService<ReportBuilder>().BuildAsync(cancellationToken);
                await scope.ServiceProvider.GetRequiredService<ReportDelivery>().SendAsync(report, cancellationToken);
                var db = scope.ServiceProvider.GetRequiredService<InsightsModuleDbContext>();
                var settings = await db.Settings.SingleAsync(s => s.Id == id, cancellationToken);
                settings.ReportSent(now);
                await db.SaveChangesAsync(cancellationToken);
                LogSent(_logger, agencyId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogFailed(_logger, ex, agencyId);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Weekly report sent for agency {AgencyId}")]
    private static partial void LogSent(ILogger logger, Guid agencyId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Weekly report for agency {AgencyId} failed")]
    private static partial void LogFailed(ILogger logger, Exception exception, Guid agencyId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Weekly report scheduler tick failed")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);
}
