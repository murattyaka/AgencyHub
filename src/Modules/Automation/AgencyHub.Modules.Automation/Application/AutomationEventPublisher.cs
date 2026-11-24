using AgencyHub.Modules.Automation.Contracts;
using AgencyHub.Modules.Automation.Domain;
using AgencyHub.Modules.Automation.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AgencyHub.Modules.Automation.Application;

/// <summary>
/// Stores a business event in the inbox when the agency has a live workflow for it; the Worker runs the workflows.
/// Never throws (the business change is already saved and must not fail because of automation).
/// </summary>
internal sealed partial class AutomationEventPublisher : IAutomationEventPublisher
{
    private readonly AutomationModuleDbContext _db;
    private readonly TenantCatalogLoader _catalog;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<AutomationEventPublisher> _logger;

    public AutomationEventPublisher(AutomationModuleDbContext db, TenantCatalogLoader catalog, TimeProvider timeProvider, ILogger<AutomationEventPublisher> logger)
    {
        _db = db;
        _catalog = catalog;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task PublishAsync(AutomationEvent automationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(automationEvent);
        InboxEvent? row = null;
        try
        {
            var type = automationEvent.Type;
            var wanted = await _db.Workflows.AsNoTracking()
                .AnyAsync(w => w.IsEnabled && w.TriggerKind == TriggerKind.Event && w.EventType == type, cancellationToken);
            if (!wanted)
            {
                return;
            }

            // Custom field values of the event's client/task are captured now, as they are at the event (ADR-046).
            var data = new Dictionary<string, string?>(automationEvent.Data);
            await _catalog.EnrichAsync(type, data, cancellationToken);
            row = new InboxEvent(type, automationEvent.SourceKey, SerializeData(data), _timeProvider.GetUtcNow());
            _db.Events.Add(row);
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            Detach(row); // the same occurrence was already stored (unique type + source key)
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Detach(row);
            LogPublishFailed(_logger, ex, automationEvent.Type);
        }
    }

    /// <summary>Keeps the stored payload within the column limit: long values are cut, never the keys.</summary>
    internal static string SerializeData(IReadOnlyDictionary<string, string?> data)
    {
        var limit = 1000;
        while (true)
        {
            var trimmed = data.ToDictionary(p => p.Key, p => p.Value is { Length: > 0 } v && v.Length > limit ? v[..limit] : p.Value);
            var json = AutomationJson.Serialize(trimmed);
            if (json.Length <= InboxEvent.DataMaxLength || limit <= 50)
            {
                return json.Length <= InboxEvent.DataMaxLength ? json : "{}";
            }

            limit /= 2;
        }
    }

    private void Detach(InboxEvent? row)
    {
        if (row is not null)
        {
            _db.Entry(row).State = EntityState.Detached;
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Automation event {EventType} could not be stored")]
    private static partial void LogPublishFailed(ILogger logger, Exception exception, string eventType);
}
